namespace Speckle.Sdk.Bundles.Handles;

/// <summary>One encoded image file in the bundle's <c>images</c> table.</summary>
public sealed class BundleImage
{
  internal BundleImage(int k, string mimeType)
  {
    K = k;
    MimeType = mimeType;
  }

  /// <summary>Dense image index inside this bundle.</summary>
  public int K { get; }

  public string MimeType { get; }

  public override string ToString() => $"image {K} ({MimeType})";
}
