using CodeWalker.Core.GameFiles.FileTypes.Builders;
using CodeWalker.GameFiles;
using SharpDX;
using System.Reflection;
using Xunit;

namespace CodeWalker.Core.Tests;

public class NavMeshReachabilityTests
{
    [Fact]
    public void StartPointsKeepConnectedRegionsOnTheirOwnFloors()
    {
        var lower = Square(0, 0);
        var connected = Square(1, 0);
        connected.Vertices[0] = lower.Vertices[1];
        connected.Vertices[3] = lower.Vertices[2];
        var upper = Square(0, 4);
        var island = Square(4, 0);
        var polygons = new List<NavSurfacePoly> { lower, connected, upper, island };

        var builder = new YnvBuilder();
        Assert.Equal(0, builder.KeepReachablePolygons(polygons, []));
        Assert.Equal(1, builder.KeepReachablePolygons(polygons, [new(0.5f, 0.5f, 0), new(4.5f, 0.5f, 0)]));
        Assert.Equal([lower, connected, island], polygons);
    }

    [Fact]
    public void InvalidStartDoesNotRemovePolygons()
    {
        var floor = Square(0, 0);
        var polygons = new List<NavSurfacePoly> { floor };
        var builder = new YnvBuilder();

        Assert.Throws<InvalidOperationException>(() =>
            builder.KeepReachablePolygons(polygons, [new(0.5f, 0.5f, 0), new(0.5f, 0.5f, 2)]));
        Assert.Same(floor, Assert.Single(polygons));
    }

    [Fact]
    public void RejectedCeilingDoesNotHideTheFloorImmediatelyBelow()
    {
        var builder = BuildWithCollision(
            new NavGenTri { Normal = -Vector3.UnitZ, Vertices = [new(-1, -1, 6), new(4, -1, 6), new(-1, 4, 6)] },
            new NavGenTri { Normal = Vector3.UnitZ, Vertices = [new(-1, -1, 5), new(4, -1, 5), new(-1, 4, 5)] });

        Assert.True(builder.PerformHeightSampling(Vector2.Zero, new Vector2(1, 1), 0, 7) > 0);
        Assert.NotNull(builder.GetHeightSampleGrid()!.GetNode(new Vector3(0, 0, 5), 0.1f, 0.1f));
    }

    [Fact]
    public void PedestrianLineOfSightRejectsLowObstacles()
    {
        var builder = BuildWithCollision(new NavGenTri
        {
            Normal = Vector3.UnitX,
            Vertices = [new(0.5f, -1, 0), new(0.5f, 1, 0), new(0.5f, 0, 0.4f)],
        });
        var method = typeof(YnvBuilder).GetMethod("LineOfSightTest", BindingFlags.NonPublic | BindingFlags.Instance)!;

        Assert.False((bool)method.Invoke(builder, [Vector3.Zero, Vector3.UnitX])!);
        Assert.True((bool)method.Invoke(builder, [new Vector3(0, 2, 0), new Vector3(1, 2, 0)])!);
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.9f, true)]
    public void ClearanceTestsPedestrianWidthAndClipsPartialVoxels(float height, bool clear)
    {
        var builder = BuildWithCollision(new NavGenTri
        {
            Normal = Vector3.UnitZ,
            Vertices = [new(1.1f, 0.96f, height), new(1.14f, 1, height), new(1.1f, 1.04f, height)],
        });
        NavGenNode[] floor = [new() { BasePosition = Vector3.Zero }, new() { BasePosition = new Vector3(3, 0, 0) },
            new() { BasePosition = new Vector3(0, 3, 0) }];
        var method = typeof(YnvBuilder).GetMethod("HasClearHeightAboveTriangle", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(clear, (bool)method.Invoke(builder, [floor, 1.8f])!);
    }

    [Fact]
    public void CoverAndClimbLinksSurviveYnvRoundTrip()
    {
        var builder = BuildWithCollision(
            new NavGenTri { Normal = Vector3.UnitX, Vertices = [new(2.1f, 0, 0), new(2.1f, 4, 0), new(2.1f, 4, 0.9f)] },
            new NavGenTri { Normal = Vector3.UnitX, Vertices = [new(2.1f, 0, 0), new(2.1f, 4, 0.9f), new(2.1f, 0, 0.9f)] });
        var file = Assert.Single(builder.ConvertToYnvFiles([Rectangle(1, 2, 1, 3), Rectangle(2.45f, 4, 1, 3)]));

        var generated = builder.GenerateTraversalFeatures();
        Assert.True(generated.CoverPoints > 0);
        Assert.True(generated.ClimbLinks > 0);
        Assert.Equal((0, 0), builder.GenerateTraversalFeatures());

        var loaded = new YnvFile();
        loaded.Load(file.Save());
        Assert.Equal(generated.CoverPoints, loaded.Points.Count);
        Assert.Equal(generated.ClimbLinks, loaded.Portals.Count);
        Assert.All(loaded.Points, point =>
        {
            Assert.Equal(0, point.Type);
            Assert.Equal(0, point.Position.Z, 3);
        });
        Assert.All(loaded.Portals, portal =>
        {
            Assert.Equal(3, portal.Type);
            Assert.NotEqual(portal.PolyIDFrom1, portal.PolyIDTo1);
            Assert.Contains((ushort)portal.Index, loaded.Polys[portal.PolyIDFrom1].PortalLinks!);
            Assert.Contains((ushort)portal.Index, loaded.Polys[portal.PolyIDTo1].PortalLinks!);
        });
    }

    [Fact]
    public void AuthoredLadderProducesSeparateAscentAndDescentPortals()
    {
        var builder = new YnvBuilder();
        var file = Assert.Single(builder.ConvertToYnvFiles([Square(1, 0), Square(1, 3)]));
        var ladder = new YnvLadder(new Vector3(1.5f, 0.5f, 0), new Vector3(1.5f, 0.5f, 3), 0, 180);
        Assert.Equal(2, builder.GenerateLadderLinks([ladder]));
        Assert.Equal(0, builder.GenerateLadderLinks([ladder]));

        var loaded = new YnvFile();
        loaded.Load(file.Save());
        Assert.Collection(loaded.Portals,
            up =>
            {
                Assert.Equal(1, up.Type);
                Assert.Equal(0, up.PolyIDFrom1);
                Assert.Equal(1, up.PolyIDTo1);
            },
            down =>
            {
                Assert.Equal(2, down.Type);
                Assert.Equal(1, down.PolyIDFrom1);
                Assert.Equal(0, down.PolyIDTo1);
            });
        Assert.All(loaded.Polys, poly => Assert.Equal(new ushort[] { 0, 1 }, poly.PortalLinks));
    }

    private static YnvBuilder BuildWithCollision(params NavGenTri[] triangles)
    {
        var octree = new NavOctree();
        octree.Build([.. triangles], new Vector3(-2, -2, -1), new Vector3(5, 5, 8));
        var builder = new YnvBuilder();
        typeof(YnvBuilder).GetField("collisionOctree", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(builder, octree);
        return builder;
    }

    private static NavSurfacePoly Square(float x, float z) => new()
    {
        Vertices =
        [
            new() { BasePosition = new Vector3(x, 0, z) },
            new() { BasePosition = new Vector3(x + 1, 0, z) },
            new() { BasePosition = new Vector3(x + 1, 1, z) },
            new() { BasePosition = new Vector3(x, 1, z) },
        ],
    };

    private static NavSurfacePoly Rectangle(float left, float right, float bottom, float top) => new()
    {
        Vertices =
        [
            new() { BasePosition = new Vector3(left, bottom, 0) },
            new() { BasePosition = new Vector3(right, bottom, 0) },
            new() { BasePosition = new Vector3(right, top, 0) },
            new() { BasePosition = new Vector3(left, top, 0) },
        ],
    };
}
