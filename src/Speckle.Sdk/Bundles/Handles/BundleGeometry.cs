namespace Speckle.Sdk.Bundles.Handles;

/// <summary>One geometry (SGEO mesh or raw host blob). Painting it is the strongest tier of the appearance ladder:
/// geometry, then object, then container.</summary>
public sealed class BundleGeometry
{
  private readonly BundleBuilder _builder;
  private BundleMaterial? _material;
  private BundleColor? _color;
  private BundleTexturedMaterial? _texturedMaterial;

  internal BundleGeometry(BundleBuilder builder, int k, int ord, bool isMesh = false)
  {
    _builder = builder;
    K = k;
    Ord = ord;
    IsMesh = isMesh;
  }

  /// <summary>Dense geometry index inside this bundle.</summary>
  public int K { get; }

  /// <summary>Draw order within its owner.</summary>
  public int Ord { get; }

  /// <summary>True for a mesh; false for curves, points and raw host blobs (a 3dm solid).</summary>
  public bool IsMesh { get; }

  /// <summary>Geometry-plane material (<c>HAS_MATERIAL</c>): the intrinsic render material.</summary>
  public BundleMaterial? Material
  {
    get => _material;
    set
    {
      if (value is null || ReferenceEquals(_material, value))
      {
        return;
      }
      _material = value;
      _builder.Pipeline.HasMaterial(K, value.K);
    }
  }

  /// <summary>Image-based material (<c>HAS_TEXTURED_MATERIAL</c>). Independent of <see cref="Material"/>: set
  /// either, both or neither. Mesh geometry only (<see cref="IsMesh"/>): nothing else has texture coordinates. A
  /// geometry carries at most one, so a second, different one throws.</summary>
  public BundleTexturedMaterial? TexturedMaterial
  {
    get => _texturedMaterial;
    set
    {
      if (value is null || ReferenceEquals(_texturedMaterial, value))
      {
        return;
      }
      if (!IsMesh)
      {
        throw new InvalidOperationException($"Geometry {K} is not a mesh; only a mesh takes a textured material.");
      }
      if (_texturedMaterial is not null)
      {
        throw new InvalidOperationException(
          $"Geometry {K} already has textured material '{_texturedMaterial.Key}'; it cannot also take '{value.Key}'."
        );
      }
      _texturedMaterial = value;
      _builder.Pipeline.HasTexturedMaterial(K, value.K);
    }
  }

  /// <summary>Geometry-plane colour (<c>HAS_COLOR</c>).</summary>
  public BundleColor? Color
  {
    get => _color;
    set
    {
      if (value is null || ReferenceEquals(_color, value))
      {
        return;
      }
      _color = value;
      _builder.Pipeline.HasColor(K, value.K);
    }
  }

  public override string ToString() => $"geometry {K} (ord {Ord})";
}
