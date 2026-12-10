namespace Speckle.Sdk.Bundles.Handles;

/// <summary>One row of the bundle's <c>textures</c> table: an image plus its UV transform and wrap modes.</summary>
public sealed class BundleTexture
{
  internal BundleTexture(int k, BundleImage image)
  {
    K = k;
    Image = image;
  }

  /// <summary>Dense texture index inside this bundle.</summary>
  public int K { get; }

  public BundleImage Image { get; }

  public override string ToString() => $"texture {K} of {Image}";
}
