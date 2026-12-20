using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace JobSweepr.Domain;

public static partial class Technology
{
    // Periods inside common product names, # and ++ convey meaning. Other punctuation separates words.
    [GeneratedRegex(@"[^\p{L}\p{Nd}#+]+")]
    private static partial Regex Separators();

    public static string Normalize(string? s)
    {
        var value = Text.Key(s).Replace("asp.net","aspnet dotnet").Replace(".net", " dotnet ")
            .Replace("node.js","nodejs").Replace("node js","nodejs").Replace("react.js","react").Replace("reactjs","react")
            .Replace("vue.js","vue").Replace("vuejs","vue").Replace("next.js","nextjs")
            .Replace("angular.js","angular").Replace("angularjs","angular")
            .Replace("c sharp","c#").Replace("csharp","c#").Replace("سی شارپ","c#").Replace("دات نت","dotnet")
            .Replace("انگولار","angular").Replace("ری اکت","react").Replace("پایتون","python")
            .Replace("جاوا اسکریپت","javascript").Replace("جاوااسکریپت","javascript").Replace("جاوا","java")
            .Replace("sqlserver","sql server").Replace("golang","go");
        return Separators().Replace(value," ").Trim();
    }

    public static IQueryable<Job> Filter(IQueryable<Job> jobs, string? selection)
    {
        var terms = (selection??"").Split([',','،'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize).Where(t=>t.Length is >0 and <=80).Distinct().Take(20).ToArray();
        if (terms.Length==0) return jobs;
        var job=Expression.Parameter(typeof(Job),"j");
        var index=Expression.Property(job,nameof(Job.TechIndex));
        Expression test=Expression.Constant(false);
        foreach(var term in terms)
            test=Expression.OrElse(test,Expression.Call(index,nameof(string.Contains),null,Expression.Constant(" "+term+" ")));
        return jobs.Where(Expression.Lambda<Func<Job,bool>>(test,job));
    }
}
