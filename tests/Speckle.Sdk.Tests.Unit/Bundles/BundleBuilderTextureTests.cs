#if NET8_0_OR_GREATER
using AwesomeAssertions;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Speckle.Objects.Geometry;
using Speckle.Sdk.Bundles;
using Speckle.Sdk.Pipelines;
using Speckle.Sdk.Pipelines.Receive.Artifacts;
using Speckle.Sdk.Pipelines.Send.Artifacts;
using SpecWrapMode = Speckle.Bundle.Spec.WrapMode;

namespace Speckle.Sdk.Tests.Unit.Bundles;

/// <summary>Textured materials written with <see cref="BundleBuilder"/>, read back from the parquet files.</summary>
public sealed class BundleBuilderTextureTests : IDisposable
{
  private static readonly SpeckleApplication s_app = new()
  {
    HostApplication = "Test",
    HostApplicationVersion = "1.0",
    Slug = "test",
    SpeckleVersion = "0.0.0",
  };

  private static readonly byte[] s_png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
  private static readonly byte[] s_jpg = [0xFF, 0xD8, 0xFF, 9, 8, 7];
  private static readonly double[] s_scaleTwice = [2, 0, 0, 0, 2, 0, 0, 0, 1];

  private readonly string _dir = Path.Combine(Path.GetTempPath(), "BundleTextureTests", Guid.NewGuid().ToString("N"));

  private static Mesh Tri(double dx = 0) =>
    new()
    {
      vertices = [dx, 0, 0, dx + 1, 0, 0, dx, 1, 0],
      faces = [3, 0, 1, 2],
      textureCoordinates = [0, 0, 1, 0, 0, 1],
      units = "m",
    };

  private string File(string suffix) => Path.Combine(_dir, $"bundle.{suffix}.parquet").Replace('\\', '/');

  private static List<object?[]> Rows(string sql)
  {
    using var db = new DuckDBConnection("Data Source=:memory:");
    db.Open();
    using var cmd = db.CreateCommand();
    cmd.CommandText = sql;
    using var reader = cmd.ExecuteReader();
    var rows = new List<object?[]>();
    while (reader.Read())
    {
      var row = new object?[reader.FieldCount];
      for (var i = 0; i < row.Length; i++)
      {
        // A blob comes back as a stream over DuckDB's own buffer, valid only while the reader is open.
        row[i] = reader.IsDBNull(i) ? null : CopyIfBlob(reader.GetValue(i));
      }
      rows.Add(row);
    }
    return rows;
  }

  [Fact]
  public void Writes_The_Three_Tables_And_The_Relation()
  {
    int brickGeometryK;
    int plainGeometryK;
    using (var b = new BundleBuilder(s_app, "m", _dir))
    {
      var diffuse = b.GetOrAddTexture(b.GetOrAddImage(s_png, "image/png"));
      var roughness = b.GetOrAddTexture(
        b.GetOrAddImage(s_jpg, "image/jpeg"),
        s_scaleTwice,
        SpecWrapMode.CLAMP,
        SpecWrapMode.MIRRORED_REPEAT
      );
      var brick = b.GetOrAddTexturedMaterial("mat-brick", "Brick", diffuse, roughness);
      var paper = b.GetOrAddTexturedMaterial("mat-paper", null, diffuse);

      var wall = b.GetOrAddObject("wall-1");
      wall.SetProperties(new Dictionary<string, object?>(), "Wall");
      var g0 = wall.AddGeometry(Tri());
      g0.TexturedMaterial = brick;
      g0.Material = b.GetOrAddMaterial("mat-brick", new("Brick", unchecked((int)0xFF804020), 1, 0, 0.8, null, null));
      wall.AddGeometry(Tri(1)).TexturedMaterial = paper;
      var g2 = wall.AddGeometry(Tri(2));
      brickGeometryK = g0.K;
      plainGeometryK = g2.K;
      b.Build();
    }

    Rows(
        $"SELECT id, name, diffuse_texture, roughness_texture, metalness_texture FROM read_parquet('{File("envelope.textured_materials")}') ORDER BY id"
      )
      .Should()
      .BeEquivalentTo(
        new List<object?[]> { new object?[] { 0, "Brick", 0, 1, null }, new object?[] { 1, null, 0, null, null } }
      );
    Rows($"SELECT id, image, transform, wrap_u, wrap_v FROM read_parquet('{File("envelope.textures")}') ORDER BY id")
      .Should()
      .BeEquivalentTo(
        new List<object?[]>
        {
          new object?[] { 0, 0, null, null, null },
          new object?[] { 1, 1, "2,0,0,0,2,0,0,0,1", 1, 2 },
        }
      );

    var images = Rows($"SELECT id, content, hash, mime_type FROM read_parquet('{File("images")}') ORDER BY id");
    images.Select(r => r[0]).Should().Equal(0, 1);
    images.Select(r => r[3]).Should().Equal("image/png", "image/jpeg");
    ((images[0][1] as byte[])!).Should().Equal(s_png);
    ((images[1][1] as byte[])!).Should().Equal(s_jpg);
    images[0][2].Should().Be(TexturedMaterialsWriter.HashImage(s_png));

    var edges = Rows(
      $"SELECT src, dst FROM read_parquet('{File("envelope.relations")}') WHERE rel = {RelKind.HasTexturedMaterial} ORDER BY src"
    );
    edges.Should().HaveCount(2);
    edges[0].Should().Equal(brickGeometryK, 0);
    edges.Select(e => e[0]).Should().NotContain(plainGeometryK);

    // The plain material on the same geometry is still written: the two are independent.
    Rows(
        $"SELECT count(*) FROM read_parquet('{File("envelope.relations")}') WHERE rel = {RelKind.HasMaterial} AND src = {brickGeometryK}"
      )
      .Single()[0]
      .Should()
      .Be(1L);
  }

  [Fact]
  public void Dedupes_Images_By_Content_And_Textures_By_Sampling()
  {
    using (var b = new BundleBuilder(s_app, "m", _dir))
    {
      var image = b.GetOrAddImage(s_png, "image/png");
      b.GetOrAddImage((byte[])s_png.Clone(), "image/png").Should().BeSameAs(image);

      var plain = b.GetOrAddTexture(image);
      b.GetOrAddTexture(image, [1, 0, 0, 0, 1, 0, 0, 0, 1], SpecWrapMode.REPEAT, null)
        .Should()
        .BeSameAs(plain, "identity and REPEAT are what NULL means");
      b.GetOrAddTexture(image, s_scaleTwice).Should().NotBeSameAs(plain);

      var m = b.GetOrAddTexturedMaterial("k", "A", plain);
      b.GetOrAddTexturedMaterial("k", "A", plain).Should().BeSameAs(m);
      b.Build();
    }

    Rows($"SELECT count(*) FROM read_parquet('{File("images")}')").Single()[0].Should().Be(1L);
    Rows($"SELECT count(*) FROM read_parquet('{File("envelope.textures")}')").Single()[0].Should().Be(2L);
  }

  [Fact]
  public void A_Key_Means_One_Textured_Material_And_A_Geometry_Takes_One()
  {
    using var b = new BundleBuilder(s_app, "m", _dir);
    var a = b.GetOrAddTexture(b.GetOrAddImage(s_png, "image/png"));
    var c = b.GetOrAddTexture(b.GetOrAddImage(s_jpg, "image/jpeg"));
    var first = b.GetOrAddTexturedMaterial("k", "A", a);

    FluentActions.Invoking(() => b.GetOrAddTexturedMaterial("k", "A", c)).Should().Throw<InvalidOperationException>();

    var obj = b.GetOrAddObject("o");
    obj.SetProperties(new Dictionary<string, object?>(), "o");
    var g = obj.AddGeometry(Tri());
    g.TexturedMaterial = first;
    g.TexturedMaterial = first; // same again is a no-op
    FluentActions
      .Invoking(() => g.TexturedMaterial = b.GetOrAddTexturedMaterial("other", null, c))
      .Should()
      .Throw<InvalidOperationException>();
  }

  [Fact]
  public void Only_A_Mesh_Takes_A_Textured_Material()
  {
    using var b = new BundleBuilder(s_app, "m", _dir);
    var brick = b.GetOrAddTexturedMaterial("k", "A", b.GetOrAddTexture(b.GetOrAddImage(s_png, "image/png")));
    var obj = b.GetOrAddObject("o");
    obj.SetProperties(new Dictionary<string, object?>(), "o");
    var solid = obj.AddRawGeometry([1, 2, 3], "3dm");

    obj.AddGeometry(Tri()).IsMesh.Should().BeTrue();
    solid.IsMesh.Should().BeFalse();
    FluentActions.Invoking(() => solid.TexturedMaterial = brick).Should().Throw<InvalidOperationException>();
  }

  [Fact]
  public void Rejects_A_Transform_That_Is_Not_3x3()
  {
    using var b = new BundleBuilder(s_app, "m", _dir);
    var image = b.GetOrAddImage(s_png, "image/png");
    FluentActions.Invoking(() => b.GetOrAddTexture(image, [1, 0, 0, 1])).Should().Throw<ArgumentException>();
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("png")]
  [InlineData("image/")]
  [InlineData("IMAGE/PNG")]
  [InlineData("text/plain")]
  public void Rejects_A_Media_Type_That_Is_Not_An_Image(string? mimeType)
  {
    using var b = new BundleBuilder(s_app, "m", _dir);
    FluentActions.Invoking(() => b.GetOrAddImage(s_png, mimeType!)).Should().Throw<ArgumentException>();
    b.GetOrAddImage(s_png, "image/webp").Should().NotBeNull();
  }

  [Fact]
  public void No_Textures_Means_No_Files()
  {
    using (var b = new BundleBuilder(s_app, "m", _dir))
    {
      var obj = b.GetOrAddObject("o");
      obj.SetProperties(new Dictionary<string, object?>(), "o");
      obj.AddGeometry(Tri());
      b.Build();
    }

    System.IO.File.Exists(File("envelope.textured_materials")).Should().BeFalse();
    System.IO.File.Exists(File("envelope.textures")).Should().BeFalse();
    System.IO.File.Exists(File("images")).Should().BeFalse();
  }

  [Fact]
  public async Task The_Reader_Ignores_Textured_Materials()
  {
    BundleFiles files;
    using (var b = new BundleBuilder(s_app, "m", _dir))
    {
      var brick = b.GetOrAddTexturedMaterial(
        "mat-brick",
        "Brick",
        b.GetOrAddTexture(b.GetOrAddImage(s_png, "image/png"))
      );
      var wall = b.GetOrAddObject("wall-1");
      wall.SetProperties(new Dictionary<string, object?>(), "Wall");
      var g = wall.AddGeometry(Tri());
      g.TexturedMaterial = brick;
      g.Material = b.GetOrAddMaterial("mat-brick", new("Brick", unchecked((int)0xFF804020), 1, 0, 0.8, null, null));
      files = b.Build();
    }

    var bundle = await ArtefactBundleReader.ReadAsync(_dir, ArtefactReadOptions.Columnar, CancellationToken.None);
    using var model = new Model(
      "p",
      "m",
      "v",
      _dir,
      files.Files,
      bundle,
      geometryDownloaded: true,
      NullLogger.Instance
    );

    var geometry = Assert.Single(model.ObjectByApplicationId("wall-1")!.Geometries);
    geometry.Material!.Name.Should().Be("Brick");
  }

  private static object CopyIfBlob(object value)
  {
    if (value is not Stream stream)
    {
      return value;
    }
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    stream.Dispose();
    return copy.ToArray();
  }

  public void Dispose()
  {
    if (Directory.Exists(_dir))
    {
      Directory.Delete(_dir, recursive: true);
    }
  }
}
#endif
