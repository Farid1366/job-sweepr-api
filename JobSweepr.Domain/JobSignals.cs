using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace JobSweepr.Domain;

public sealed record ListingCopy(long Id, string Source, string Url, string Title, bool Read);

public static class JobSignals
{
    public static void Update(Job j)
    {
        var experience = Digits(Text.Key(j.Experience));
        j.YearsRequired = Years(experience);
        j.Seniority = Level(Text.Key(j.Title+" "+experience));
        (j.PayFrom,j.PayTo) = Pay(j.Salary,j.Source);
        j.Industry = Sector(Text.Key(j.Company+" "+j.About),Text.Key(j.Category));
        j.GroupKey = Fingerprint(j);
    }

    static string Digits(string text) => Regex.Replace(text,@"\d",m=>char.GetNumericValue(m.Value[0]).ToString(CultureInfo.InvariantCulture));

    static int? Years(string experience)
    {
        if (experience=="" || experience.Contains("اعلام نشده")) return null;
        if (Regex.IsMatch(experience,@"کمتر از|سابقه ندارد|مهم نیست|بدون سابقه|no experience|less than")) return 0;
        string[] persian = ["صفر","یک","دو","سه","چهار","پنج","شش","هفت","هشت","نه","ده"];
        for (var i=0;i<persian.Length;i++)
            experience=Regex.Replace(experience,@"\b"+persian[i]+@"\b",i.ToString(CultureInfo.InvariantCulture));
        var match=Regex.Match(experience,@"\b(\d{1,2})\s*\+?\s*(?:تا|الی|سال|years?|yrs?|[-–])");
        return match.Success ? int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture) : null;
    }

    static string Level(string text)
    {
        if (Regex.IsMatch(text,@"\b(intern(ship)?|کارآموزی?|کار آموزی?)\b")) return "intern";
        if (Regex.IsMatch(text,@"\b(team lead|lead|head of|manager|director|سرپرست|مدیر|راهبر)\b") &&
            !Regex.IsMatch(text,@"دستیار مدیر|assistant to|مدیر عامل یار")) return "lead";
        if (Regex.IsMatch(text,@"\b(senior|sr|principal|ارشد|سینیور)\b")) return "senior";
        if (Regex.IsMatch(text,@"\b(junior|jr|entry level|جونیور|تازه کار)\b")) return "junior";
        if (Regex.IsMatch(text,@"\b(mid(?:dle)?([ -]level)?|میدلول|میانی)\b")) return "mid";
        return "";
    }

    // Amounts are stored in tomans. Do not silently scale unlabeled small values or convert other currencies.
    public static (int? From,int? To) Pay(string salary,string source)
    {
        var text = Digits(Text.Key(salary)).Replace("٬","").Replace(",","").Replace('٫','.');
        if (text=="" || Regex.IsMatch(text,@"توافقی|ساعتی|روزانه|usd|eur|[$€]|hourly")) return (null,null);
        bool rial = Regex.IsMatch(text,@"ریال|\birr\b");
        bool millions=text.Contains("میلیون") || text.Contains("million");
        if(!rial && !millions && !Regex.IsMatch(text,@"تومان|تومن|toman|irt\b") && source!="quera")return (null,null);
        var values = new List<int>();
        foreach(Match m in Regex.Matches(text,@"\d+(?:\.\d+)?"))
        {
            if(!double.TryParse(m.Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double value))continue;
            if(millions && value<2000)value*=1_000_000;
            if(rial)value/=10;
            if(value>=100_000 && value<=int.MaxValue)values.Add((int)value);
        }
        if(values.Count==0 || values.Count>2)return (null,null);
        if(values.Count==2)return (values.Min(),values.Max());
        if (Regex.IsMatch(text,@"حداکثر|^تا |up to"))return (null,values[0]);
        if (Regex.IsMatch(text,@"حداقل|^از |from |\+"))return (values[0],null);
        return (values[0],values[0]);
    }

    static readonly (string Key,string Pattern)[] Sectors =
    [
        ("health", @"بیمارستان|داروسازی|دارویی|تجهیزات پزشکی|درمانگاه|pharma|healthcare|hospital"),
        ("finance", @"بانک |بانکداری|بیمه |سرمایه گذاری|کارگزاری|پرداخت الکترونیک|فین تک|banking|fintech|insurance"),
        ("logistics", @"لجستیک|حمل و نقل|هواپیمایی|ترابری|logistics|transportation|airlines"),
        ("education", @"آموزشگاه|دانشگاه|مدرسه|مؤسسه آموزشی|education|university|academy"),
        ("commerce", @"فروشگاه|خرده فروشی|تجارت الکترونیک|پخش کالا|e-commerce|ecommerce|retail"),
        ("hospitality", @"رستوران|هتل|گردشگری|مسافرتی|restaurant|hotel|tourism"),
        ("energy", @"نفت و گاز|پتروشیمی|نیروگاه|oil and gas|petroleum|energy"),
        ("construction", @"ساختمانی|عمرانی|ساخت و ساز|املاک|real estate|construction"),
        ("manufacturing", @"کارخانه|تولیدکننده|تولید کننده|صنایع غذایی|صنایع فولاد|خودروسازی|تولیدی|manufacturing|automotive"),
        ("technology", @"نرم افزار|فناوری اطلاعات|تکنولوژی|برنامه نویسی|ارتباطات|software|information technology|telecom|programming"),
        ("media", @"آژانس تبلیغاتی|انتشارات|خبرگزاری|رسانه|advertising agency|publishing")
    ];
    static string Sector(string company,string category)
    {
        foreach(var input in new[]{company,category})
            foreach(var (key,pattern) in Sectors)
                if(Regex.IsMatch(input,pattern))return key;
        return "";
    }

    static string Fingerprint(Job j)
    {
        var city=Text.Key(j.Location).Split(['،',',','('],StringSplitOptions.TrimEntries)[0];
        city=city switch {"tehran"=>"تهران","isfahan"=>"اصفهان","mashhad"=>"مشهد","shiraz"=>"شیراز","karaj"=>"کرج",_=>city};
        var title=Regex.Replace(Text.Key(j.Title),@"^استخدام\s+","");
        title=Regex.Replace(title,@"[\s،:()\-–—_/]+"," ").Trim();
        // Never group anonymous ads or ads without a usable location.
        var key = city=="" && !j.Remote || string.IsNullOrWhiteSpace(j.Company) || title==""
            ? j.Source+"\n"+j.ExternalId : title+"\n"+city+"\n"+j.Remote;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
}
