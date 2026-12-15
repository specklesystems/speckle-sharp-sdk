using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Speckle.Sdk.Tests.Unit.Credentials;

public enum GraphQLWebSocketServerKind
{
  /// <summary>subscriptions-transport-ws on ws 7: selects the first offered subprotocol, closes 1002 unless it is graphql-ws</summary>
  Legacy,

  /// <summary>graphql-ws 6 with its handleProtocols: selects graphql-transport-ws wherever it is offered, closes 4406 otherwise</summary>
  Next,
}

public sealed record GraphQLWebSocketConnection(
  IReadOnlyList<string> OfferedProtocols,
  string? SelectedProtocol,
  JsonNode? InitPayload
);

/// <summary>
/// Loopback GraphQL WebSocket server that mirrors the subprotocol selection, authentication and
/// first-event delivery of the legacy Speckle server and of Speckle Next.
/// </summary>
public sealed class GraphQLWebSocketTestServer : IAsyncDisposable
{
  public const string GRAPHQL_WS = "graphql-ws";
  public const string GRAPHQL_TRANSPORT_WS = "graphql-transport-ws";

  private readonly GraphQLWebSocketServerKind _kind;
  private readonly string _expectedAuthorization;
  private readonly JsonNode _eventData;
  private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
  private readonly CancellationTokenSource _cts = new();
  private readonly ConcurrentQueue<GraphQLWebSocketConnection> _connections = new();
  private readonly ConcurrentBag<Task> _handlers = new();
  private readonly Task _acceptLoop;

  public GraphQLWebSocketTestServer(GraphQLWebSocketServerKind kind, string expectedAuthorization, JsonNode eventData)
  {
    _kind = kind;
    _expectedAuthorization = expectedAuthorization;
    _eventData = eventData;
    _listener.Start();
    _acceptLoop = AcceptLoop();
  }

  public Uri ServerUrl => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");

  public IReadOnlyList<GraphQLWebSocketConnection> Connections => _connections.ToArray();

  private async Task AcceptLoop()
  {
    while (!_cts.IsCancellationRequested)
    {
      TcpClient tcp;
      try
      {
        tcp = await _listener.AcceptTcpClientAsync(_cts.Token);
      }
      catch (OperationCanceledException)
      {
        return;
      }
      _handlers.Add(Handle(tcp));
    }
  }

  private async Task Handle(TcpClient tcp)
  {
    using var _ = tcp;
    var stream = tcp.GetStream();
    var headers = await ReadUpgradeHeaders(stream);
    var offered = headers
      .Where(h => h.Key.Equals("Sec-WebSocket-Protocol", StringComparison.OrdinalIgnoreCase))
      .SelectMany(h => h.Value.Split(','))
      .Select(p => p.Trim())
      .Where(p => p.Length > 0)
      .ToList();
    var key = headers.First(h => h.Key.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase)).Value;

    string? selected = _kind switch
    {
      GraphQLWebSocketServerKind.Legacy => offered.FirstOrDefault(),
      _ => offered.Contains(GRAPHQL_TRANSPORT_WS) ? GRAPHQL_TRANSPORT_WS : null,
    };

    // RFC 6455 §4.2.2 mandates SHA-1 for Sec-WebSocket-Accept
#pragma warning disable CA5350
    var accept = Convert.ToBase64String(
      SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
    );
#pragma warning restore CA5350
    var response = new StringBuilder()
      .Append("HTTP/1.1 101 Switching Protocols\r\n")
      .Append("Upgrade: websocket\r\nConnection: Upgrade\r\n")
      .Append($"Sec-WebSocket-Accept: {accept}\r\n");
    if (selected is not null)
    {
      response.Append($"Sec-WebSocket-Protocol: {selected}\r\n");
    }
    response.Append("\r\n");
    await stream.WriteAsync(Encoding.ASCII.GetBytes(response.ToString()), _cts.Token);

    using var socket = WebSocket.CreateFromStream(stream, true, selected, Timeout.InfiniteTimeSpan);

    if (_kind == GraphQLWebSocketServerKind.Legacy && selected != GRAPHQL_WS)
    {
      _connections.Enqueue(new(offered, selected, null));
      await socket.CloseOutputAsync(WebSocketCloseStatus.ProtocolError, null, _cts.Token);
      return;
    }
    if (_kind == GraphQLWebSocketServerKind.Next && selected is null)
    {
      _connections.Enqueue(new(offered, selected, null));
      await socket.CloseOutputAsync((WebSocketCloseStatus)4406, "Subprotocol not acceptable", _cts.Token);
      return;
    }

    var init = await Receive(socket);
    var payload = init?["payload"];
    _connections.Enqueue(new(offered, selected, payload?.DeepClone()));

    var authorization = payload?["Authorization"]?.GetValue<string>() ?? payload?["authorization"]?.GetValue<string>();
    if (authorization != _expectedAuthorization)
    {
      if (selected == GRAPHQL_TRANSPORT_WS)
      {
        await socket.CloseOutputAsync((WebSocketCloseStatus)4403, "Forbidden", _cts.Token);
      }
      else
      {
        await Send(socket, new JsonObject { ["type"] = "connection_error", ["payload"] = new JsonObject() });
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _cts.Token);
      }
      return;
    }

    await Send(socket, new JsonObject { ["type"] = "connection_ack" });

    var expectedType = selected == GRAPHQL_TRANSPORT_WS ? "subscribe" : "start";
    var eventType = selected == GRAPHQL_TRANSPORT_WS ? "next" : "data";
    while (await Receive(socket) is { } message)
    {
      if (message["type"]?.GetValue<string>() == expectedType)
      {
        await Send(
          socket,
          new JsonObject
          {
            ["id"] = message["id"]!.GetValue<string>(),
            ["type"] = eventType,
            ["payload"] = new JsonObject { ["data"] = _eventData.DeepClone() },
          }
        );
      }
    }
  }

  private static async Task<List<KeyValuePair<string, string>>> ReadUpgradeHeaders(NetworkStream stream)
  {
    var bytes = new List<byte>();
    var buffer = new byte[1];
    while (bytes.Count < 4 || !(bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n'))
    {
      if (await stream.ReadAsync(buffer) == 0)
      {
        throw new IOException("Connection closed during the WebSocket handshake");
      }
      bytes.Add(buffer[0]);
    }
    return Encoding
      .ASCII.GetString(bytes.ToArray())
      .Split("\r\n")
      .Skip(1)
      .Where(line => line.Contains(':'))
      .Select(line => new KeyValuePair<string, string>(
        line[..line.IndexOf(':')].Trim(),
        line[(line.IndexOf(':') + 1)..].Trim()
      ))
      .ToList();
  }

  private async Task<JsonNode?> Receive(WebSocket socket)
  {
    var buffer = new byte[16 * 1024];
    using var message = new MemoryStream();
    while (true)
    {
      WebSocketReceiveResult result;
      try
      {
        result = await socket.ReceiveAsync(buffer, _cts.Token);
      }
      catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
      {
        return null;
      }
      if (result.MessageType == WebSocketMessageType.Close)
      {
        return null;
      }
      message.Write(buffer, 0, result.Count);
      if (result.EndOfMessage)
      {
        return JsonNode.Parse(message.ToArray());
      }
    }
  }

  private async Task Send(WebSocket socket, JsonNode message) =>
    await socket.SendAsync(
      Encoding.UTF8.GetBytes(message.ToJsonString(new JsonSerializerOptions())),
      WebSocketMessageType.Text,
      true,
      _cts.Token
    );

  public async ValueTask DisposeAsync()
  {
    await _cts.CancelAsync();
    _listener.Dispose();
    await _acceptLoop;
    try
    {
      await Task.WhenAll(_handlers);
    }
    catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException) { }
    _cts.Dispose();
  }
}
