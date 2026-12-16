using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexLimitsWidget;

public sealed record ApiBalance(string Organization,
    [property: System.Text.Json.Serialization.JsonRequired] decimal Dollars,
    DateTimeOffset ObservedAt, bool Connected)
{
    // Optional exact display name, kept outside the checkout and the application binary.
    public static readonly string Org = Environment.GetEnvironmentVariable("CODEX_WIDGET_ORG")?.Trim() ?? "";
    public static bool Configured => Org.Length > 0;
    public const string Page = "https://platform.openai.com/settings/organization/billing/overview";
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexLimitsWidget");
    private static readonly string FileName = Path.Combine(Root, "api-balance.json");
    public static bool TryAmount(string? raw, out decimal amount)
    {
        amount = 0;
        if (raw is null || raw.Length > 36) return false;
        var v = raw.Trim().Replace('−','-').Replace('\u00a0',' ').Replace('\u202f',' ');
        if (Regex.IsMatch(v,@"\d +\d") && !Regex.IsMatch(v,@"^(?:-?\$? *|\$ *-)[0-9]{1,3}(?: [0-9]{3})+(?:[,.]\d{2})? *\$?$")) return false;
        v = v.Replace(" ","");
        if (!Regex.IsMatch(v, @"^(?:-?\$[\d,.]+|\$-[\d,.]+|-?[\d,.]+\$)$")) return false;
        v = v.Replace("$", "");
        if (!Regex.IsMatch(v, @"^-?(?:\d+|\d{1,3}(?:,\d{3})+)\.\d{2}$") &&
            !Regex.IsMatch(v, @"^-?(?:\d+|\d{1,3}(?:\.\d{3})+),\d{2}$") &&
            !Regex.IsMatch(v, @"^-?\d+$")) return false;
        if (v.Length > 2 && v[^3] == ',') v = v.Replace(".", "").Replace(',', '.');
        else v = v.Replace(",", "");
        return decimal.TryParse(v, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out amount) && Math.Abs(amount) < 1_000_000_000;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => Dollars.ToString("$0.00;-$0.00;$0.00", CultureInfo.InvariantCulture);
    public bool IsFresh(DateTimeOffset now) => Connected && ObservedAt <= now && now - ObservedAt <= TimeSpan.FromMinutes(10);
    public static ApiBalance? Load() => LoadFrom(FileName);
    internal static ApiBalance? LoadFrom(string file)
    {
        try
        {
            if (!Configured || new FileInfo(file).Length > 2048) return null;
            var b = JsonSerializer.Deserialize<ApiBalance>(File.ReadAllText(file));
            return b is { Dollars: > -1000000000 and < 1000000000 } && b.Organization == Org &&
                b.Dollars == decimal.Round(b.Dollars, 2) && b.ObservedAt <= DateTimeOffset.UtcNow && b.ObservedAt.Year >= 2020 ? b : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public void Save()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FileName + ".tmp", FileName, true);
    }
}
