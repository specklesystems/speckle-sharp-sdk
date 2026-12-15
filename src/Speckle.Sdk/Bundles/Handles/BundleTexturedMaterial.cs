namespace Speckle.Sdk.Bundles.Handles;

/// <summary>One image-based material in the bundle's <c>textured_materials</c> table. Not a node, and not tied
/// to a <see cref="BundleMaterial"/>.</summary>
public sealed class BundleTexturedMaterial
{
  internal BundleTexturedMaterial(
    int k,
    string key,
    string? name,
    BundleTexture diffuse,
    BundleTexture? roughness,
    BundleTexture? metalness
  )
  {
    K = k;
    Key = key;
    Name = name;
    Diffuse = diffuse;
    Roughness = roughness;
    Metalness = metalness;
  }

  /// <summary>Dense textured-material index inside this bundle.</summary>
  public int K { get; }

  /// <summary>The intern key this textured material was added under.</summary>
  public string Key { get; }

  public string? Name { get; }

  /// <summary>Base colour; the image's alpha channel is the opacity.</summary>
  public BundleTexture Diffuse { get; }

  public BundleTexture? Roughness { get; }

  public BundleTexture? Metalness { get; }

  public override string ToString() => $"textured material {K} '{Key}'";
}
