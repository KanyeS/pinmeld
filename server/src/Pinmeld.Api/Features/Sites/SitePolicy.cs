using System.Text;
using System.Text.RegularExpressions;

using Pinmeld.Domain.Docs;

namespace Pinmeld.Api.Features.Sites;

/// <summary>
/// How a hosted site's files are made to run in a sandbox at <c>/sites/{slug}/</c>: the CSP that keeps it away from Pinmeld,
/// absolute paths rewritten to the site's folder, and a shim for the browser storage a sandboxed page doesn't have.
/// </summary>
internal static partial class SitePolicy
{
    /// <summary>
    /// The sandbox: scripts, forms, popups and dialogs work, but never <c>allow-same-origin</c>, so the page runs in an
    /// opaque origin. It can't read Pinmeld's storage, and browsers treat its requests to Pinmeld as cross-site, so the
    /// session cookie (SameSite=Lax) isn't sent with them. Nor <c>allow-popups-to-escape-sandbox</c>: its popups stay sandboxed.
    /// </summary>
    public const string Sandbox = "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads";

    /// <summary>Hosts prototypes commonly load fonts, libraries and pictures from, allowed for every site.</summary>
    public static readonly string[] CommonHosts =
    [
        "fonts.googleapis.com", "fonts.gstatic.com", "cdn.jsdelivr.net", "unpkg.com", "cdnjs.cloudflare.com", "cdn.tailwindcss.com",
        "esm.sh", "images.unsplash.com", "picsum.photos", "fastly.picsum.photos", "i.pravatar.cc", "placehold.co",
    ];

    /// <summary>
    /// The site's Content-Security-Policy. Every fetch (scripts, styles, pictures, fetch/XHR, WebSockets, workers, frames)
    /// and form may only go to the site's own folder (<paramref name="origin"/> plus <c>/sites/{slug}/</c>: CSP matches by
    /// path), <c>data:</c> and <c>blob:</c>, and <paramref name="externalHosts"/>. Pinmeld's own origin is never listed bare,
    /// so the browser refuses anything else on it (its API) before a request is sent.
    /// </summary>
    public static string Csp(string origin, string slug, IEnumerable<string> externalHosts)
    {
        var hosts = string.Concat(CommonHosts.Concat(externalHosts).Distinct(StringComparer.Ordinal).Select(h => $" https://{h}"));
        var own = $"{origin}{HostedSite.PathOf(slug)}";
        return $"{Sandbox}; default-src {own} data: blob: 'unsafe-inline' 'unsafe-eval' 'wasm-unsafe-eval'{hosts}; "
            + $"form-action {own}{hosts}; base-uri 'none'; frame-ancestors 'none'";
    }

    /// <summary>
    /// Points absolute paths (<c>/assets/app.js</c>, as Vite writes them by default) at the site's folder: in HTML attributes,
    /// CSS <c>url()</c> and <c>@import</c>, and the <c>/assets/</c> paths and preload helper in Vite's JavaScript. Other files
    /// are left as they are. Builds made with <c>base: './'</c> need none of it.
    /// </summary>
    public static string? Rewrite(string path, string text, string slug)
    {
        var prefix = HostedSite.PathOf(slug);
        var changed = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => HtmlPath().Replace(text, m => m.Groups[1].Value + prefix),
            ".css" => CssPath().Replace(text, m => m.Groups[1].Value + prefix),
            ".js" or ".mjs" => VitePreload().Replace(ViteAsset().Replace(text, m => m.Groups[1].Value + prefix + "assets/"), $"return\"{prefix}\"+"),
            _ => null,
        };
        return changed == text ? null : changed;
    }

    /// <summary>
    /// Run first in every page: a sandboxed page has no localStorage, sessionStorage or cookies (using them throws), which
    /// breaks most prototypes. These stand-ins keep values in memory instead, until the page is reloaded.
    /// </summary>
    public const string StorageShim =
        "<script>(function(){function m(){var d=new Map();return{getItem:function(k){k=String(k);return d.has(k)?d.get(k):null},"
        + "setItem:function(k,v){d.set(String(k),String(v))},removeItem:function(k){d.delete(String(k))},clear:function(){d.clear()},"
        + "key:function(i){var k=Array.from(d.keys())[i];return k===undefined?null:k},get length(){return d.size}}}"
        + "['localStorage','sessionStorage'].forEach(function(n){try{window[n].length}catch(e){try{Object.defineProperty(window,n,{value:m(),configurable:true})}catch(_){}}});"
        + "try{document.cookie}catch(e){var c=new Map();try{Object.defineProperty(document,'cookie',{configurable:true,"
        + "get:function(){return Array.from(c,function(p){return p[0]+'='+p[1]}).join('; ')},"
        + "set:function(v){var p=String(v).split(';')[0],i=p.indexOf('='),k=(i<0?p:p.slice(0,i)).trim();"
        + "if(/max-age=0|expires=thu, 01 jan 1970/i.test(String(v)))c.delete(k);else c.set(k,i<0?'':p.slice(i+1).trim())}})}catch(_){}}"
        + "})();</script>";

    /// <summary>The page with <see cref="StorageShim"/> first in its head (or first of all, without one).</summary>
    public static byte[] WithShim(byte[] html)
    {
        var text = Encoding.UTF8.GetString(html);
        var head = HeadTag().Match(text);
        var at = head.Success ? head.Index + head.Length : HtmlTag().Match(text) is { Success: true } h ? h.Index + h.Length : 0;
        return Encoding.UTF8.GetBytes(text.Insert(at, StorageShim));
    }

    [GeneratedRegex(@"(\s(?:src|href|action|poster|data)\s*=\s*[""']?)/(?![/\\])", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 5000)]
    private static partial Regex HtmlPath();

    [GeneratedRegex(@"((?:url\(\s*[""']?|@import\s+[""']))/(?![/\\])", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 5000)]
    private static partial Regex CssPath();

    [GeneratedRegex(@"([""'`])/assets/", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex ViteAsset();

    /// <summary>Vite's preload helper with <c>base: '/'</c>: <c>return"/"+e</c>.</summary>
    [GeneratedRegex(@"return\s*""/""\s*\+", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex VitePreload();

    [GeneratedRegex(@"<head(?:\s[^>]*)?>", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 2000)]
    private static partial Regex HeadTag();

    [GeneratedRegex(@"<html(?:\s[^>]*)?>", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 2000)]
    private static partial Regex HtmlTag();
}
