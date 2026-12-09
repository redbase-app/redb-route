using System.Data;
using System.Globalization;

namespace redb.Route.Sql;

/// <summary>
/// One parameter of <see cref="SqlEndpointOptions.ProcedureParams"/>: <c>DIR:name:DbType[(size)|(precision,scale)][:expression]</c>.
/// </summary>
/// <remarks>
/// The size or the precision lives in parentheses right after the type name, inside the third segment. Everything after
/// the third colon is the expression, verbatim and colons included, exactly as before the parentheses existed, so a
/// numeric expression such as <c>IN:n:Int32:5</c> stays the value 5. A type followed by parentheses was not a valid
/// <see cref="DbType"/> name before, so no definition that parsed earlier changes its meaning.
/// </remarks>
internal readonly record struct SqlProcedureParamDefinition(
    SqlParamDirection Direction, string Name, DbType DbType, string? Expression, int? Size, byte? Precision, byte? Scale)
{
    /// <summary>Precision of an OUT or INOUT <see cref="DbType.Decimal"/> declared without one.</summary>
    internal const byte DefaultDecimalPrecision = 38;

    /// <summary>Scale of an OUT or INOUT <see cref="DbType.Decimal"/> declared without one.</summary>
    internal const byte DefaultDecimalScale = 18;

    /// <summary>The parameter returns a value: OUT or INOUT.</summary>
    internal bool ReturnsValue => Direction is SqlParamDirection.Out or SqlParamDirection.InOut;

    /// <summary>
    /// The size to bind: the declared one, otherwise -1 (unlimited) for an OUT or INOUT variable-length string or binary,
    /// otherwise null (left to the driver).
    /// </summary>
    internal int? EffectiveSize => Size ?? (ReturnsValue && DbType is DbType.String or DbType.AnsiString or DbType.Binary ? -1 : null);

    /// <summary>
    /// Precision and scale to bind: the declared ones, otherwise <see cref="DefaultDecimalPrecision"/> and
    /// <see cref="DefaultDecimalScale"/> for an OUT or INOUT <see cref="DbType.Decimal"/>, otherwise null.
    /// </summary>
    internal (byte Precision, byte Scale)? EffectivePrecision =>
        Precision is { } precision ? (precision, Scale ?? 0)
        : ReturnsValue && DbType == DbType.Decimal ? (DefaultDecimalPrecision, DefaultDecimalScale)
        : null;

    /// <summary>Parses the comma-separated definitions; an entry with fewer than three segments is skipped, as before.</summary>
    /// <exception cref="ArgumentException">The parentheses after a type name are malformed.</exception>
    internal static List<SqlProcedureParamDefinition> Parse(string? definitions)
    {
        var result = new List<SqlProcedureParamDefinition>();
        if (string.IsNullOrEmpty(definitions))
            return result;

        var parts = definitions.Split(',', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var segments = part.Split(':', 4);

            // "Decimal(18,4)" was cut by the comma split: the type segment opens a parenthesis the part does not close.
            if (segments.Length == 3 && segments[2].Contains('(') && !segments[2].Contains(')') && i + 1 < parts.Length)
            {
                part = part + "," + parts[++i];
                segments = part.Split(':', 4);
            }

            if (segments.Length < 3) continue;

            var direction = Enum.Parse<SqlParamDirection>(segments[0], ignoreCase: true);
            var name = segments[1];
            var (dbType, size, precision, scale) = ParseType(segments[2], part);
            var expression = segments.Length > 3 ? segments[3] : null;

            result.Add(new SqlProcedureParamDefinition(direction, name, dbType, expression, size, precision, scale));
        }

        return result;
    }

    private static (DbType DbType, int? Size, byte? Precision, byte? Scale) ParseType(string segment, string definition)
    {
        var open = segment.IndexOf('(');
        if (open < 0)
            return (Enum.Parse<DbType>(segment, ignoreCase: true), null, null, null);

        if (!segment.EndsWith(')'))
            throw Malformed(definition, "the parenthesis after the type is not closed at the end of the type segment");

        var dbType = Enum.Parse<DbType>(segment[..open], ignoreCase: true);
        var arguments = segment[(open + 1)..^1].Split(',');

        if (dbType is DbType.Decimal or DbType.VarNumeric)
        {
            if (arguments.Length > 2)
                throw Malformed(definition, "a decimal takes (precision) or (precision,scale)");
            var precision = ParseByte(arguments[0], definition, "precision", min: 1);
            var scale = arguments.Length == 2 ? ParseByte(arguments[1], definition, "scale", min: 0) : (byte)0;
            if (scale > precision)
                throw Malformed(definition, $"the scale {scale} exceeds the precision {precision}");
            return (dbType, null, precision, scale);
        }

        if (arguments.Length != 1)
            throw Malformed(definition, "a size is one number or max");
        var text = arguments[0].Trim();
        if (text.Equals("max", StringComparison.OrdinalIgnoreCase))
            return (dbType, -1, null, null);
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var size) || (size < 1 && size != -1))
            throw Malformed(definition, $"the size '{text}' is not a positive number, -1 or max");
        return (dbType, size, null, null);
    }

    private static byte ParseByte(string text, string definition, string what, int min)
    {
        if (!byte.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min)
            throw Malformed(definition, $"the {what} '{text.Trim()}' is not a number from {min} to 255");
        return value;
    }

    private static ArgumentException Malformed(string definition, string reason) =>
        new($"procedureParams entry '{definition}': {reason}. The form is DIR:name:DbType[(size)|(precision,scale)][:expression].");
}
