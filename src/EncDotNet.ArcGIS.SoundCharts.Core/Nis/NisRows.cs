using System.Text.RegularExpressions;
using EncDotNet.S100.Datasets.Nis;

namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// Turns rows of an S-57 Nautical Information System (NIS), read through any
/// geodatabase API, into EncDotNet.S100's NIS model, the way its file
/// geodatabase source does, so a NIS read through Pro translates like one read
/// from files.
/// </summary>
/// <remarks>
/// The NIS feature classes are the tables with <c>FCSubtype</c> and
/// <c>LNAM</c> fields, plus <c>PLTS_COLLECTIONS</c>; other <c>PLTS_*</c> and
/// <c>GDB_*</c> tables are bookkeeping. A row's object class is its subtype's
/// name when that starts with an S-57 acronym (<c>BOYSPP_BuoySpecialPurpose</c>
/// gives <c>BOYSPP</c>), else the whole name, else the subtype code.
/// Relationships come from <c>PLTS_FREL</c>.
/// </remarks>
public static partial class NisRows
{
    /// <summary>The field that holds a row's subtype code.</summary>
    public const string SubtypeField = "FCSubtype";

    /// <summary>The field that holds a feature's S-57 long name.</summary>
    public const string LongNameField = "LNAM";

    /// <summary>The field that names a feature's source cell.</summary>
    public const string DatasetNameField = "DSNM";

    /// <summary>The field that holds a feature's compilation scale.</summary>
    public const string CompilationScaleField = "PLTS_COMP_SCALE";

    /// <summary>The field that marks a deleted feature.</summary>
    public const string DeletedField = "IS_DELETE";

    /// <summary>The table of S-57 collection objects, read as features.</summary>
    public const string CollectionsTable = "PLTS_COLLECTIONS";

    /// <summary>The table of feature-to-feature relationships.</summary>
    public const string RelationshipsTable = "PLTS_FREL";

    /// <summary>
    /// Gets a table's name without its database and owner qualifiers:
    /// <c>nis.NIS.DepthsA</c> gives <c>DepthsA</c>.
    /// </summary>
    /// <param name="name">The table name as the geodatabase gives it.</param>
    /// <returns>The last dot-separated part.</returns>
    public static string UnqualifiedName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name[(dot + 1)..];
    }

    /// <summary>Gets whether a table is read as NIS features.</summary>
    /// <param name="name">The table name, qualified or not.</param>
    /// <param name="fieldNames">The table's field names.</param>
    /// <returns><see langword="true"/> for a NIS feature class or the collections table.</returns>
    public static bool IsFeatureTable(string name, IEnumerable<string> fieldNames)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fieldNames);

        var table = UnqualifiedName(name);
        if (table.StartsWith("GDB_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (table.StartsWith("PLTS_", StringComparison.OrdinalIgnoreCase)
            && !table.Equals(CollectionsTable, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fields = new HashSet<string>(fieldNames, StringComparer.OrdinalIgnoreCase);
        return fields.Contains(SubtypeField) && fields.Contains(LongNameField);
    }

    /// <summary>Gets the S-57 object class of a row from its subtype.</summary>
    /// <param name="code">The row's subtype code, or <see langword="null"/>.</param>
    /// <param name="subtypes">The table's subtype names by code.</param>
    /// <returns>The acronym, the subtype's name, the code as text, or an empty string without a code.</returns>
    public static string ObjectClassOf(object? code, IReadOnlyDictionary<int, string> subtypes)
    {
        ArgumentNullException.ThrowIfNull(subtypes);

        if (NormalizeValue(code) is not int value)
        {
            return string.Empty;
        }

        if (!subtypes.TryGetValue(value, out var name))
        {
            return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return AcronymPrefix().IsMatch(name) ? name[..6] : name;
    }

    /// <summary>
    /// Gets a field value as the NIS model holds it: <see cref="short"/> and
    /// <see cref="byte"/> as <see cref="int"/>, <see cref="float"/> as
    /// <see cref="double"/>, <see cref="DateTimeOffset"/> as its UTC
    /// <see cref="DateTime"/>, and <see cref="DBNull"/> as
    /// <see langword="null"/>. Other values are kept.
    /// </summary>
    /// <param name="value">The value a geodatabase API returned.</param>
    /// <returns>The value for <see cref="NisFeature.Attributes"/>.</returns>
    public static object? NormalizeValue(object? value) => value switch
    {
        null or DBNull => null,
        short s => (int)s,
        byte b => (int)b,
        float f => (double)f,
        DateTimeOffset o => o.UtcDateTime,
        _ => value,
    };

    /// <summary>Creates the NIS feature of one row.</summary>
    /// <param name="table">The table name, qualified or not.</param>
    /// <param name="objectId">The row's object id.</param>
    /// <param name="values">The row's attribute fields by name: no object id or geometry fields.</param>
    /// <param name="subtypes">The table's subtype names by code.</param>
    /// <param name="geometry">The row's geometry in WGS 84, or <see langword="null"/>.</param>
    /// <returns>The feature.</returns>
    public static NisFeature CreateFeature(
        string table,
        long objectId,
        IEnumerable<KeyValuePair<string, object?>> values,
        IReadOnlyDictionary<int, string> subtypes,
        NisGeometry? geometry)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(subtypes);

        var attributes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, raw) in values)
        {
            if (NormalizeValue(raw) is { } value)
            {
                attributes[name] = value;
            }
        }

        attributes.TryGetValue(SubtypeField, out var subtype);
        return new NisFeature
        {
            FeatureClass = UnqualifiedName(table),
            ObjectClass = ObjectClassOf(subtype, subtypes),
            ObjectId = objectId,
            LongName = attributes.TryGetValue(LongNameField, out var lnam) ? lnam as string : null,
            DatasetName = attributes.TryGetValue(DatasetNameField, out var dsnm) ? dsnm as string : null,
            CompilationScale = attributes.TryGetValue(CompilationScaleField, out var scale) && scale is int s ? s : null,
            IsDeleted = attributes.TryGetValue(DeletedField, out var deleted) && deleted is int d && d != 0,
            Geometry = geometry,
            Attributes = attributes,
        };
    }

    /// <summary>Creates the relationship of one <c>PLTS_FREL</c> row.</summary>
    /// <param name="source">The <c>SRC_LNAM</c> value.</param>
    /// <param name="destination">The <c>DEST_LNAM</c> value.</param>
    /// <param name="kind">The <c>RIND</c> value.</param>
    /// <returns>The relationship, or <see langword="null"/> for a row without both names or with an unknown kind.</returns>
    public static NisRelationship? CreateRelationship(object? source, object? destination, object? kind)
    {
        if (NormalizeValue(source) is not string s || NormalizeValue(destination) is not string d)
        {
            return null;
        }

        if (NormalizeValue(kind) is not int k || k is < 1 or > 3)
        {
            return null;
        }

        return new NisRelationship(s, d, (NisRelationshipKind)k);
    }

    [GeneratedRegex("^[A-Z0-9$_]{6}(_|$)")]
    private static partial Regex AcronymPrefix();
}
