using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Pinmeld.Api.Html;

/// <summary>
/// Draws the few pages the server makes itself, from Razor components (<c>.razor</c> files). Use one rather than building
/// HTML in a string: it escapes every value it's given, so nothing people typed can become markup.
/// </summary>
internal static class HtmlPages
{
    /// <summary>The page as a response. <paramref name="parameters"/> are the component's, by name.</summary>
    public static async Task<IResult> RenderAsync<TPage>(
        HttpContext http, Dictionary<string, object?>? parameters = null, int statusCode = StatusCodes.Status200OK)
        where TPage : IComponent
    {
        await using var renderer = new HtmlRenderer(http.RequestServices, http.RequestServices.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TPage>(ParameterView.FromDictionary(parameters ?? []))).ToHtmlString());
        return TypedResults.Content(html, "text/html; charset=utf-8", statusCode: statusCode);
    }
}
