using System.Text.RegularExpressions;

namespace JobSweepr.Domain;

// One directory entry per employer. Jobs retain the original name and logo reported by each board.
public sealed class CompanyProfile
{
    public int Id { get; set; }
    public bool Watched { get; set; }
    public string Name { get; set; } = "";
    public string NativeKey { get; set; } = "";
    public string LatinKey { get; set; } = "";
    public string Logo { get; set; } = "";
    public string AlternateLogo { get; set; } = "";

    public static string Key(string name) => Text.Key(name).Replace(" ", "").Replace("\u200f","").Replace("\u200e","");
    public static CompanyProfile From(string name, string logo)
    {
        string[] parts = name.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool Native(string part) => Regex.IsMatch(part, @"[\u0620-\u06FF]");
        var p = new CompanyProfile { Logo = logo };
        if (parts.Length == 2 && Native(parts[0]) != Native(parts[1]))
        {
            string local = parts.First(Native);
            string english = parts.First(x=>!Native(x));
            p.Name = local + " | " + english;
            p.NativeKey = Key(local);
            p.LatinKey = Key(english);
        }
        else
        {
            p.Name = name.Trim();
            if (Native(name)) p.NativeKey = Key(name);
            else p.LatinKey = Key(name);
        }
        return p;
    }

    public bool Compatible(CompanyProfile other) =>
        (NativeKey.Length == 0 || other.NativeKey.Length == 0 || NativeKey == other.NativeKey) &&
        (LatinKey.Length == 0 || other.LatinKey.Length == 0 || LatinKey == other.LatinKey) &&
        (NativeKey.Length > 0 && NativeKey == other.NativeKey || LatinKey.Length > 0 && LatinKey == other.LatinKey);

    public void Enrich(CompanyProfile other)
    {
        if (other.NativeKey.Length > 0 && other.LatinKey.Length > 0 && (NativeKey == "" || LatinKey == ""))
        {
            Name = other.Name;
            NativeKey = other.NativeKey;
            LatinKey = other.LatinKey;
        }
        Watched |= other.Watched;
        AddLogo(other.Logo);
        AddLogo(other.AlternateLogo);
    }

    void AddLogo(string value)
    {
        if (value.Length == 0 || value == Logo || value == AlternateLogo) return;
        if (Logo.Length == 0) Logo = value;
        else if (AlternateLogo.Length == 0) AlternateLogo = value;
    }
}
