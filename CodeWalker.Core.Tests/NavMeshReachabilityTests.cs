using CodeWalker.Core.GameFiles.FileTypes.Builders;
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
}
