namespace TSSE.GameAdapters.Editing;

/// <summary>
/// Skill fields supported by the historical TS-SE Tool profile editor. Their presence and
/// encoded scalar types must still be confirmed in each selected save; this catalog is not a
/// current ETS2/ATS compatibility declaration.
/// </summary>
public static class LegacyProfileSkillCatalog
{
    private static readonly string[] Names = ["adr", "long_dist", "heavy", "fragile", "urgent", "mechanical"];
    private static readonly IReadOnlyList<string> ReadOnlyNames = Array.AsReadOnly(Names);

    public static IReadOnlyList<string> FieldNames => ReadOnlyNames;

    public static bool Contains(string fieldName)
        => FieldNames.Contains(fieldName, StringComparer.Ordinal);

    public static byte MaximumRank(string fieldName) => fieldName switch
    {
        "adr" => 63,
        "long_dist" or "heavy" or "fragile" or "urgent" or "mechanical" => 6,
        _ => throw new ArgumentException("Unknown legacy profile skill field.", nameof(fieldName))
    };
}
