using System.Text.Json.Nodes;
using AwesomeAssertions;
using GraphQL;
using Microsoft.Extensions.DependencyInjection;
using Speckle.Sdk.Api;
using Speckle.Sdk.Api.GraphQL.Enums;
using Speckle.Sdk.Api.GraphQL.Models;
using Speckle.Sdk.Credentials;
using static Speckle.Sdk.Tests.Unit.Credentials.GraphQLWebSocketTestServer;

namespace Speckle.Sdk.Tests.Unit.Credentials;

public sealed class GraphQLClientFactoryWebSocketTests
{
  private const string TOKEN = "test-token";
  private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);
  private static readonly JsonNode s_event = JsonNode.Parse("""{ "data": { "id": "model-1", "type": "DELETED" } }""")!;

  private readonly IServiceProvider _serviceProvider = TestServiceSetup.GetServiceProvider();

  [Theory]
  [InlineData(GraphQLWebSocketServerKind.Legacy, GRAPHQL_WS)]
  [InlineData(GraphQLWebSocketServerKind.Next, GRAPHQL_TRANSPORT_WS)]
  public async Task Subscription_ReceivesAuthenticatedEvent_OverTheProtocolTheServerSelects(
    GraphQLWebSocketServerKind serverKind,
    string expectedProtocol
  )
  {
    await using var server = new GraphQLWebSocketTestServer(serverKind, $"Bearer {TOKEN}", s_event);
    var account = new Account
    {
      token = TOKEN,
      serverInfo = new ServerInfo { url = server.ServerUrl.AbsoluteUri },
    };
    using var client = (Client)_serviceProvider.GetRequiredService<IClientFactory>().Create(account);
    var received = new TaskCompletionSource<ProjectModelsUpdatedMessage>(
      TaskCreationOptions.RunContinuationsAsynchronously
    );

    using var subscription = client.Subscription.CreateProjectModelsUpdatedSubscription("project-1");
    subscription.Listeners += (_, message) => received.TrySetResult(message);
    var message = await received.Task.WaitAsync(s_timeout);

    message.id.Should().Be("model-1");
    message.type.Should().Be(ProjectModelsUpdatedMessageType.DELETED);
    client.GQLClient.WebSocketSubProtocol.Should().Be(expectedProtocol);
    var connection = server.Connections.Should().ContainSingle().Subject;
    connection.OfferedProtocols.Should().Equal(GRAPHQL_WS, GRAPHQL_TRANSPORT_WS);
    connection.SelectedProtocol.Should().Be(expectedProtocol);
  }

  [Theory]
  [InlineData("wrong-token")]
  [InlineData(null)]
  public async Task NextSubscription_WithInvalidOrMissingToken_TerminatesWithoutReconnecting(string? token)
  {
    await using var server = new GraphQLWebSocketTestServer(
      GraphQLWebSocketServerKind.Next,
      $"Bearer {TOKEN}",
      s_event
    );
    using var gqlClient = _serviceProvider
      .GetRequiredService<IGraphQLClientFactory>()
      .CreateGraphQLClient(server.ServerUrl, token);
    var outcome = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);

    using var subscription = gqlClient
      .CreateSubscriptionStream<object>(new GraphQLRequest("subscription { ping }"))
      .Subscribe(
        _ => outcome.TrySetException(new InvalidOperationException("received an event without valid credentials")),
        ex => outcome.TrySetResult(ex),
        () => outcome.TrySetException(new InvalidOperationException("completed instead of failing"))
      );
    await outcome.Task.WaitAsync(s_timeout);

    var connection = server.Connections.Should().ContainSingle().Subject;
    connection.SelectedProtocol.Should().Be(GRAPHQL_TRANSPORT_WS);
  }
}
