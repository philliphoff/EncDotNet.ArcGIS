using ArcGIS.Core.Data;
using ArcGIS.Core.Geometry;
using EncDotNet.S100.Datasets.Nis;

namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// Reads an S-57 Nautical Information System through Pro's geodatabase API,
/// so file, mobile and enterprise geodatabases, edit versions and edits in
/// progress all read the way Pro sees them. Rows become EncDotNet.S100's NIS
/// model through <see cref="NisRows"/>, as its file geodatabase source makes
/// them.
/// </summary>
internal static class ProNisReader
{
    // Curves are densified to straight segments within about 0.1 m.
    private const double CurveDeviationDegrees = 1e-6;

    /// <summary>Gets whether a geodatabase holds a NIS: a feature class with the NIS fields. Call on the MCT.</summary>
    /// <param name="geodatabase">The geodatabase.</param>
    /// <returns><see langword="true"/> when it has one.</returns>
    public static bool IsNis(Geodatabase geodatabase)
    {
        ArgumentNullException.ThrowIfNull(geodatabase);
        return geodatabase.GetDefinitions<FeatureClassDefinition>()
            .Any(d => NisRows.IsFeatureTable(d.GetName(), d.GetFields().Select(f => f.Name)));
    }

    /// <summary>
    /// Reads every NIS feature and relationship into memory. Call on the MCT;
    /// translate the result off it.
    /// </summary>
    /// <param name="geodatabase">The geodatabase.</param>
    /// <param name="cancellationToken">Stops between rows.</param>
    /// <returns>The NIS, with deleted rows included as the model marks them.</returns>
    public static InMemoryNisSource Read(Geodatabase geodatabase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(geodatabase);

        var features = new List<NisFeature>();
        var definitions = geodatabase.GetDefinitions<FeatureClassDefinition>().Cast<TableDefinition>()
            .Concat(geodatabase.GetDefinitions<TableDefinition>())
            .ToList();
        TableDefinition? relationships = null;
        foreach (var definition in definitions)
        {
            var name = definition.GetName();
            if (NisRows.UnqualifiedName(name).Equals(NisRows.RelationshipsTable, StringComparison.OrdinalIgnoreCase))
            {
                relationships = definition;
            }
            else if (NisRows.IsFeatureTable(name, definition.GetFields().Select(f => f.Name)))
            {
                ReadFeatures(geodatabase, definition, features, cancellationToken);
            }
        }

        return new InMemoryNisSource(features, relationships is null ? [] : ReadRelationships(geodatabase, relationships, cancellationToken));
    }

    private static void ReadFeatures(Geodatabase geodatabase, TableDefinition definition, List<NisFeature> features, CancellationToken cancellationToken)
    {
        var name = definition.GetName();
        var subtypes = definition.GetSubtypes().ToDictionary(s => s.GetCode(), s => s.GetName());
        var fields = definition.GetFields()
            .Select((field, index) => (field.Name, field.FieldType, Index: index))
            .Where(f => f.FieldType is not (FieldType.OID or FieldType.Geometry or FieldType.Blob or FieldType.Raster))
            .ToList();

        using var table = definition is FeatureClassDefinition
            ? geodatabase.OpenDataset<FeatureClass>(name)
            : geodatabase.OpenDataset<Table>(name);
        using var cursor = table.Search(null, false);
        while (cursor.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var row = cursor.Current;
            var values = fields.Select(f => new KeyValuePair<string, object?>(f.Name, row[f.Index]));
            var geometry = row is Feature feature ? ToNis(feature.GetShape()) : null;
            features.Add(NisRows.CreateFeature(name, row.GetObjectID(), values, subtypes, geometry));
        }
    }

    private static List<NisRelationship> ReadRelationships(Geodatabase geodatabase, TableDefinition definition, CancellationToken cancellationToken)
    {
        var fields = definition.GetFields().Select(f => f.Name).ToList();
        int source = IndexOf(fields, "SRC_LNAM"), destination = IndexOf(fields, "DEST_LNAM"), kind = IndexOf(fields, "RIND");
        var relationships = new List<NisRelationship>();
        if (source < 0 || destination < 0 || kind < 0)
        {
            return relationships;
        }

        using var table = geodatabase.OpenDataset<Table>(definition.GetName());
        using var cursor = table.Search(null, false);
        while (cursor.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var row = cursor.Current;
            if (NisRows.CreateRelationship(row[source], row[destination], row[kind]) is { } relationship)
            {
                relationships.Add(relationship);
            }
        }

        return relationships;
    }

    private static int IndexOf(List<string> fields, string name)
        => fields.FindIndex(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Converts a Pro geometry to the NIS model, in WGS 84 with curves densified.</summary>
    /// <param name="geometry">The geometry, or <see langword="null"/>.</param>
    /// <returns>The NIS geometry, or <see langword="null"/> for none or an empty one.</returns>
    internal static NisGeometry? ToNis(Geometry? geometry)
    {
        if (geometry is null || geometry.IsEmpty)
        {
            return null;
        }

        if (geometry.SpatialReference is { } reference && reference.Wkid != SpatialReferences.WGS84.Wkid)
        {
            geometry = GeometryEngine.Instance.Project(geometry, SpatialReferences.WGS84);
        }

        if (geometry is Multipart { HasCurves: true })
        {
            geometry = GeometryEngine.Instance.DensifyByDeviation(geometry, CurveDeviationDegrees);
        }

        return geometry switch
        {
            MapPoint point => NisGeometry.FromPoint(Position(point)),
            Multipoint multipoint => new NisGeometry(NisGeometryKind.MultiPoint, [multipoint.Points.Select(Position).ToList()]),
            Polyline line => new NisGeometry(NisGeometryKind.Line, Parts(line)),
            Polygon polygon => new NisGeometry(NisGeometryKind.Area, Parts(polygon)),
            _ => null,
        };
    }

    private static List<IReadOnlyList<NisPosition>> Parts(Multipart multipart)
    {
        var parts = new List<IReadOnlyList<NisPosition>>();
        foreach (var segments in multipart.Parts)
        {
            var positions = new List<NisPosition>(segments.Count + 1);
            foreach (var segment in segments)
            {
                positions.Add(Position(segment.StartPoint));
            }

            if (segments.Count > 0)
            {
                positions.Add(Position(segments[^1].EndPoint));
            }

            parts.Add(positions);
        }

        return parts;
    }

    private static NisPosition Position(MapPoint point)
        => new(point.X, point.Y, point.HasZ ? point.Z : null);
}
