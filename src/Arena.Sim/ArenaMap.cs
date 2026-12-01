using System.Text.Json;

namespace Arena.Sim;

public readonly record struct Wall(double MinX, double MinY, double MaxX, double MaxY);

public enum PickupKind : byte { Shield = 0, Speed = 1 }

public readonly record struct PickupSpot(PickupKind Kind, double X, double Y);

/// <summary>Static level geometry: axis-aligned walls, spawn points and pickup spots.</summary>
public sealed class ArenaMap
{
    public required string Name { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public required Wall[] Walls { get; init; }
    public required (double X, double Y)[] Spawns { get; init; }
    public required PickupSpot[] Pickups { get; init; }

    private static readonly Lazy<ArenaMap> DefaultMap = new(() =>
    {
        using var stream = typeof(ArenaMap).Assembly.GetManifestResourceStream("map.json")
            ?? throw new InvalidOperationException("map.json resource missing");
        return Parse(stream);
    });

    public static ArenaMap Default => DefaultMap.Value;

    public static ArenaMap Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new ArenaMap
        {
            Name = root.GetProperty("name").GetString()!,
            Width = root.GetProperty("width").GetDouble(),
            Height = root.GetProperty("height").GetDouble(),
            Walls = root.GetProperty("walls").EnumerateArray()
                .Select(w => new Wall(w[0].GetDouble(), w[1].GetDouble(), w[2].GetDouble(), w[3].GetDouble()))
                .ToArray(),
            Spawns = root.GetProperty("spawns").EnumerateArray()
                .Select(s => (s[0].GetDouble(), s[1].GetDouble()))
                .ToArray(),
            Pickups = root.GetProperty("pickups").EnumerateArray()
                .Select(p => new PickupSpot(
                    p.GetProperty("kind").GetString() switch
                    {
                        "shield" => PickupKind.Shield,
                        "speed" => PickupKind.Speed,
                        var k => throw new InvalidDataException($"unknown pickup kind {k}"),
                    },
                    p.GetProperty("x").GetDouble(),
                    p.GetProperty("y").GetDouble()))
                .ToArray(),
        };
    }
}
