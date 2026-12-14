using System;
using System.Collections.Generic;
using SharpDX;

namespace CodeWalker.Core.GameFiles.FileTypes.Builders;

// Rasterize collision triangles on demand so empty areas and stacked levels
// do not need a dense 3D allocation.
internal sealed class NavCollisionVoxels(NavOctree octree)
{
    private const float CellSize = 0.25f;
    private readonly Dictionary<(int X, int Y, int Z), bool> occupancy = new();

    public bool IsClear(Vector3 min, Vector3 max)
    {
        int x0 = CellIndex(min.X), y0 = CellIndex(min.Y), z0 = CellIndex(min.Z);
        int x1 = CellIndex(max.X), y1 = CellIndex(max.Y), z1 = CellIndex(max.Z);
        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            if (!IsOccupied(x, y, z)) continue;

            // Refine partial cells against the requested volume. A floor that
            // shares a voxel with the clearance box is not necessarily inside it.
            return !IntersectsCollision(min, max);
        }
        return true;
    }

    private bool IsOccupied(int x, int y, int z)
    {
        var index = (x, y, z);
        if (occupancy.TryGetValue(index, out bool occupied)) return occupied;

        var min = new Vector3(x, y, z) * CellSize;
        occupied = IntersectsCollision(min, min + new Vector3(CellSize));
        if (occupancy.Count == 131072) occupancy.Clear();
        occupancy[index] = occupied;
        return occupied;
    }

    private bool IntersectsCollision(Vector3 min, Vector3 max)
    {
        foreach (var triangle in octree.GetTrianglesInBounds(min, max))
        {
            if (TriangleIntersectsBox(triangle.Vertices, min, max)) return true;
        }
        return false;
    }

    private static int CellIndex(float value) => (int)MathF.Floor(value / CellSize);

    private static bool TriangleIntersectsBox(Vector3[] vertices, Vector3 min, Vector3 max)
    {
        // Clip the triangle against all six planes of the box. A triangle
        // whose bounding box overlaps the voxel may still miss the voxel.
        Span<Vector3> first = stackalloc Vector3[12];
        Span<Vector3> second = stackalloc Vector3[12];
        vertices.AsSpan(0, 3).CopyTo(first);
        int count = 3;
        for (int axis = 0; axis < 3; axis++)
        {
            count = Clip(first[..count], second, axis, min[axis], 1);
            if (count == 0) return false;
            count = Clip(second[..count], first, axis, max[axis], -1);
            if (count == 0) return false;
        }
        return true;
    }

    private static int Clip(ReadOnlySpan<Vector3> input, Span<Vector3> output, int axis, float plane, int sign)
    {
        int count = 0;
        var previous = input[^1];
        float distance = (previous[axis] - plane) * sign;
        foreach (var vertex in input)
        {
            float nextDistance = (vertex[axis] - plane) * sign;
            if ((distance >= 0) != (nextDistance >= 0))
                output[count++] = Vector3.Lerp(previous, vertex, distance / (distance - nextDistance));
            if (nextDistance >= 0) output[count++] = vertex;
            previous = vertex;
            distance = nextDistance;
        }
        return count;
    }
}
