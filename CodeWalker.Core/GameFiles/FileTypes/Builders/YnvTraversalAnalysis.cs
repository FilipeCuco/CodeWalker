using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CodeWalker.GameFiles;
using SharpDX;

namespace CodeWalker.Core.GameFiles.FileTypes.Builders;

public readonly record struct YnvLadder(Vector3 Bottom, Vector3 Top, float BottomHeading, float TopHeading);

internal sealed class YnvTraversalAnalysis(NavOctree collision, NavCollisionVoxels voxels, float pedestrianHeight)
{
    private const byte LowWallCover = 0;
    private const byte ClimbObjectPortal = 3;
    private const float PolygonBucketSize = 4f;
    private const float CoverSpacing = 1.5f;

    public (int CoverPoints, int ClimbLinks) Generate(YnvFile file, CancellationToken token)
    {
        int initialPoints = file.Points.Count;
        int initialPortals = file.Portals.Count;
        var polygonBuckets = IndexPolygons(file.Polys);
        var linkedPolygons = file.Portals.Select(portal => ((int)portal.PolyIDFrom1, (int)portal.PolyIDTo1)).ToHashSet();
        var coverPositions = file.Points.Select(point => Bucket(point.Position, 0.5f)).ToHashSet();

        foreach (var polygon in file.Polys)
        {
            token.ThrowIfCancellationRequested();
            var vertices = polygon.Vertices;
            if (polygon.B07_IsWater || polygon.B06_SteepSlope || vertices is not { Length: >= 3 } ||
                polygon.Edges is not { } edges || edges.Length != vertices.Length) continue;

            var center = polygon.Position;
            for (int i = 0; i < edges.Length; i++)
            {
                var edge = edges[i];
                if (edge.Poly1 != null && edge.Poly1 != polygon) continue;
                if (edge.Poly1 == null && edge.PolyID1 != 0x3fff && edge.AreaID1 != 0x3fff) continue;

                var first = vertices[i];
                var second = vertices[(i + 1) % vertices.Length];
                var delta = second - first;
                var length = new Vector2(delta.X, delta.Y).Length();
                if (length < 0.55f) continue;

                var outward = new Vector3(delta.Y, -delta.X, 0) / length;
                if (Vector3.Dot(center - first, outward) > 0) outward = -outward;
                int samples = Math.Max(1, (int)MathF.Floor(length / CoverSpacing));
                for (int sample = 0; sample < samples; sample++)
                {
                    var boundary = Vector3.Lerp(first, second, (sample + 0.5f) / samples);
                    var stance = boundary - outward * 0.25f;
                    if (!TryProject(polygon, stance, out stance) || !CanStand(stance)) continue;

                    var wall = collision.RayIntersect(stance + Vector3.UnitZ * 0.55f, outward, 0.7f);
                    if (wall.Triangle is not { } wallTriangle ||
                        Vector3.Dot(wallTriangle.Normal, wallTriangle.Normal) < 0.5f ||
                        Math.Abs(wallTriangle.Normal.Z) > 0.25f) continue;

                    if (!collision.RayIntersect(stance + Vector3.UnitZ * 1.35f, outward, 0.7f).Hit &&
                        file.Points.Count < 8191 && coverPositions.Add(Bucket(stance, 0.5f)))
                    {
                        file.Points.Add(new YnvPoint
                        {
                            Ynv = file,
                            Index = file.Points.Count,
                            Position = stance,
                            Type = LowWallCover,
                            Angle = EncodeHeading(MathF.Atan2(-outward.X, outward.Y)),
                        });
                    }

                    var landing = FindLanding(polygonBuckets, polygon, boundary + outward * 0.85f);
                    if (landing is not { } exit || !CanClimb(stance, exit.Point) ||
                        file.Portals.Count >= ushort.MaxValue || (polygon.PortalLinks?.Length ?? 0) >= byte.MaxValue ||
                        (exit.Polygon.PortalLinks?.Length ?? 0) >= byte.MaxValue ||
                        !linkedPolygons.Add((polygon.Index, exit.Polygon.Index))) continue;

                    AddPortal(file, polygon, exit.Polygon, stance, exit.Point, ClimbObjectPortal,
                        EncodeHeading(MathF.Atan2(-outward.X, outward.Y)));
                }
            }
        }

        return (file.Points.Count - initialPoints, file.Portals.Count - initialPortals);
    }

    public static bool AddLadder(YnvFile file, YnvLadder ladder)
    {
        var buckets = IndexPolygons(file.Polys);
        var bottom = ResolveEndpoint(buckets, ladder.Bottom);
        var top = ResolveEndpoint(buckets, ladder.Top);
        if (bottom is not { } low || top is not { } high || low.Polygon == high.Polygon ||
            high.Point.Z - low.Point.Z < 0.6f || file.Portals.Count > ushort.MaxValue - 2 ||
            (low.Polygon.PortalLinks?.Length ?? 0) > byte.MaxValue - 2 ||
            (high.Polygon.PortalLinks?.Length ?? 0) > byte.MaxValue - 2) return false;

        if (!file.Portals.Any(portal => portal.Type == 1 && portal.PolyIDFrom1 == low.Polygon.Index &&
            Vector3.DistanceSquared(portal.PositionFrom, low.Point) < 0.01f &&
            Vector3.DistanceSquared(portal.PositionTo, high.Point) < 0.01f))
        {
            AddPortal(file, low.Polygon, high.Polygon, low.Point, high.Point, 1,
                EncodeHeading(ladder.BottomHeading * MathF.PI / 180f));
            AddPortal(file, high.Polygon, low.Polygon, high.Point, low.Point, 2,
                EncodeHeading(ladder.TopHeading * MathF.PI / 180f));
        }
        return true;
    }

    private static void AddPortal(YnvFile file, YnvPoly from, YnvPoly to, Vector3 start, Vector3 end, byte type, byte heading)
    {
        var index = (ushort)file.Portals.Count;
        file.Portals.Add(new YnvPortal
        {
            Ynv = file,
            Index = index,
            Type = type,
            Angle = heading,
            PositionFrom = start,
            PositionTo = end,
            AreaIDFrom = (ushort)file.AreaID,
            AreaIDTo = (ushort)file.AreaID,
            PolyIDFrom1 = (ushort)from.Index,
            PolyIDFrom2 = (ushort)from.Index,
            PolyIDTo1 = (ushort)to.Index,
            PolyIDTo2 = (ushort)to.Index,
        });
        from.PortalLinks = [.. from.PortalLinks ?? [], index];
        to.PortalLinks = [.. to.PortalLinks ?? [], index];
    }

    private static (YnvPoly Polygon, Vector3 Point)? ResolveEndpoint(
        Dictionary<(int X, int Y), List<YnvPoly>> buckets, Vector3 position)
    {
        var bucket = Bucket(position, PolygonBucketSize);
        if (!buckets.TryGetValue((bucket.X, bucket.Y), out var candidates)) return null;

        (YnvPoly Polygon, Vector3 Point)? best = null;
        float distance = 0.5f;
        foreach (var polygon in candidates)
        {
            if (polygon.B07_IsWater || polygon.B06_SteepSlope || polygon.Index >= 0x3fff ||
                !TryProject(polygon, position, out var projected)) continue;

            float delta = Math.Abs(position.Z - projected.Z);
            if (delta > distance) continue;
            distance = delta;
            best = (polygon, projected);
        }
        return best;
    }

    private bool CanStand(Vector3 point) => voxels.IsClear(
        point + new Vector3(-0.15f, -0.15f, 0.2f), point + new Vector3(0.15f, 0.15f, pedestrianHeight));

    private bool CanClimb(Vector3 from, Vector3 to)
    {
        if (!CanStand(to)) return false;

        float rise = Math.Max(from.Z, to.Z) + 1.25f;
        var start = new Vector3(from.X, from.Y, rise);
        var end = new Vector3(to.X, to.Y, rise);
        var delta = end - start;
        float length = delta.Length();
        if (length <= 0.01f || collision.RayIntersect(start, delta / length, length).Hit) return false;

        // Check headroom at the highest part of the transfer.
        var middle = (start + end) * 0.5f;
        return voxels.IsClear(middle + new Vector3(-0.15f, -0.15f, 0), middle + new Vector3(0.15f, 0.15f, 0.65f));
    }

    private static (YnvPoly Polygon, Vector3 Point)? FindLanding(
        Dictionary<(int X, int Y), List<YnvPoly>> buckets, YnvPoly source, Vector3 position)
    {
        var bucket = Bucket(position, PolygonBucketSize);
        if (!buckets.TryGetValue((bucket.X, bucket.Y), out var candidates)) return null;

        (YnvPoly Polygon, Vector3 Point)? best = null;
        float nearest = float.MaxValue;
        foreach (var polygon in candidates)
        {
            if (polygon == source || polygon.B07_IsWater || polygon.B06_SteepSlope ||
                polygon.Index >= 0x3fff || source.Index >= 0x3fff || !TryProject(polygon, position, out var projected)) continue;

            float delta = projected.Z - position.Z;
            if (delta < -0.2f || delta > 1f || Math.Abs(delta) >= nearest) continue;
            nearest = Math.Abs(delta);
            best = (polygon, projected);
        }

        return best;
    }

    private static Dictionary<(int X, int Y), List<YnvPoly>> IndexPolygons(List<YnvPoly> polygons)
    {
        var buckets = new Dictionary<(int X, int Y), List<YnvPoly>>();
        foreach (var polygon in polygons)
        {
            if (polygon.Vertices is not { Length: >= 3 } vertices) continue;
            var min = Bucket(new Vector3(vertices.Min(v => v.X), vertices.Min(v => v.Y), 0), PolygonBucketSize);
            var max = Bucket(new Vector3(vertices.Max(v => v.X), vertices.Max(v => v.Y), 0), PolygonBucketSize);
            for (int x = min.X; x <= max.X; x++)
            for (int y = min.Y; y <= max.Y; y++)
            {
                if (!buckets.TryGetValue((x, y), out var list)) buckets[(x, y)] = list = [];
                list.Add(polygon);
            }
        }
        return buckets;
    }

    private static bool TryProject(YnvPoly polygon, Vector3 position, out Vector3 projected)
    {
        projected = position;
        var vertices = polygon.Vertices;
        if (vertices is not { Length: >= 3 }) return false;

        var origin = vertices[0];
        var offset = position - origin;
        for (int i = 1; i < vertices.Length - 1; i++)
        {
            var first = vertices[i] - origin;
            var second = vertices[i + 1] - origin;
            float cross = first.X * second.Y - first.Y * second.X;
            if (Math.Abs(cross) < 1e-6f) continue;

            float u = (offset.X * second.Y - offset.Y * second.X) / cross;
            float v = (first.X * offset.Y - first.Y * offset.X) / cross;
            if (u < -1e-5f || v < -1e-5f || u + v > 1.00001f) continue;
            projected.Z = origin.Z + first.Z * u + second.Z * v;
            return true;
        }
        return false;
    }

    private static (int X, int Y, int Z) Bucket(Vector3 position, float size) =>
        ((int)MathF.Floor(position.X / size), (int)MathF.Floor(position.Y / size), (int)MathF.Floor(position.Z / size));

    private static byte EncodeHeading(float angle) =>
        (byte)(((int)(angle * (255f / (2 * MathF.PI))) + 255) % 255);
}
