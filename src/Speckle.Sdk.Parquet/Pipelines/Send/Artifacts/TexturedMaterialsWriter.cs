using System.Security.Cryptography;
using Speckle.Bundle.Spec;
#if !NET8_0_OR_GREATER
using System.Globalization;
#endif

namespace Speckle.Sdk.Pipelines.Send.Artifacts;

/// <summary>
/// Writer for the three OPTIONAL textured-material files:
/// <code>
///   {base}.envelope.textured_materials.parquet(id, name, diffuse_texture, roughness_texture, metalness_texture)
///   {base}.envelope.textures.parquet(id, image, transform, wrap_u, wrap_v)
///   {base}.images.parquet(id, content, hash, mime_type)
/// </code>
/// The three ship together or not at all, so one writer owns all of them. Lazily constructed so a bundle with
/// no textures ships NO files. Ids are the caller's dense K; rows must arrive in id order (the consumer indexes
/// them positionally). Not thread-safe: calls are sequential.
/// </summary>
public sealed class TexturedMaterialsWriter : IDisposable
{
  private readonly ParquetTableWriter _materials;
  private readonly ParquetTableWriter _textures;
  private readonly ParquetTableWriter _images;
  private bool _completed;

  public TexturedMaterialsWriter(string outputDir, string baseName, ParquetWriteScheduler scheduler)
  {
    Directory.CreateDirectory(outputDir);
    _materials = new ParquetTableWriter(
      Path.Combine(outputDir, $"{baseName}.envelope.textured_materials.parquet"),
      BundleSchemas.TexturedMaterials,
      BundleCols.TexturedMaterials.ColumnCount,
      scheduler
    );
    _textures = new ParquetTableWriter(
      Path.Combine(outputDir, $"{baseName}.envelope.textures.parquet"),
      BundleSchemas.Textures,
      BundleCols.Textures.ColumnCount,
      scheduler
    );
    _images = new ParquetTableWriter(
      Path.Combine(outputDir, $"{baseName}.images.parquet"),
      BundleSchemas.Images,
      BundleCols.Images.ColumnCount,
      scheduler
    );
  }

  public void AddTexturedMaterial(
    int id,
    string? name,
    int diffuseTexture,
    int? roughnessTexture,
    int? metalnessTexture
  )
  {
    ThrowIfCompleted();
    _materials.AddRow(id, name, diffuseTexture, roughnessTexture, metalnessTexture);
  }

  /// <param name="transform">Row-major 3x3 as CSV, or null for identity.</param>
  public void AddTexture(int id, int image, string? transform, int? wrapU, int? wrapV)
  {
    ThrowIfCompleted();
    _textures.AddRow(id, image, transform, wrapU, wrapV);
  }

  /// <param name="hash"><see cref="HashImage"/> of <paramref name="content"/>.</param>
  public void AddImage(int id, byte[] content, string hash, string mimeType)
  {
    ThrowIfCompleted();
    _images.AddRow(id, content, hash, mimeType);
  }

  /// <summary>The <c>images.hash</c> of an encoded image: lowercase hex SHA-256 of its bytes.</summary>
  public static string HashImage(byte[] content)
  {
#if NET8_0_OR_GREATER
    return Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
#else
    using var sha = SHA256.Create();
    byte[] hash = sha.ComputeHash(content);
    var sb = new System.Text.StringBuilder(hash.Length * 2);
    foreach (byte b in hash)
    {
      sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
    }
    return sb.ToString();
#endif
  }

  public void Complete()
  {
    if (_completed)
    {
      return;
    }
    _completed = true;
    _materials.Complete();
    _textures.Complete();
    _images.Complete();
  }

  public void Dispose()
  {
    if (_completed)
    {
      return;
    }
    _completed = true;
#pragma warning disable CA1031 // cleanup path: swallow so the original failure propagates unmasked
    try
    {
      _materials.Dispose();
    }
    catch (Exception)
    {
      // Intentionally ignored.
    }
    try
    {
      _textures.Dispose();
    }
    catch (Exception)
    {
      // Intentionally ignored.
    }
    try
    {
      _images.Dispose();
    }
    catch (Exception)
    {
      // Intentionally ignored.
    }
#pragma warning restore CA1031
  }

  private void ThrowIfCompleted()
  {
    if (_completed)
    {
      throw new InvalidOperationException("Writer already completed.");
    }
  }
}
