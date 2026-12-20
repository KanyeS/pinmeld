using AngleSharp.Html;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Text;

namespace Pinmeld.Api.Hosting;

/// <summary>A tag, piece of text, comment or doctype in HTML, and where it is in it.</summary>
internal readonly record struct HtmlPiece(HtmlToken Token, int Start, int End)
{
    public bool IsText => Token.Type == HtmlTokenType.Character;

    public bool IsStart(string name) => Token.Type == HtmlTokenType.StartTag && Token.Name == name;

    public bool IsEnd(string name) => Token.Type == HtmlTokenType.EndTag && Token.Name == name;

    /// <summary>A start tag's attribute, with its entities decoded; null if it hasn't one.</summary>
    public string? Attribute(string name) => (Token as HtmlTagToken)?.Attributes.Where(a => a.Name == name).Select(a => a.Value).FirstOrDefault();
}

/// <summary>
/// Reads HTML a piece at a time, by the same rules as a browser: what's in a comment, a script or an attribute's value is
/// never taken for a tag. Pieces rather than a document, as the HTML is other people's: there's no tree that nesting could
/// make too deep, and reading stops when the caller does.
/// </summary>
internal static class HtmlTokens
{
    public static IEnumerable<HtmlPiece> Read(string html)
    {
        using var tokenizer = new HtmlTokenizer(new TextSource(html), HtmlEntityProvider.Resolver);
        while (true)
        {
            var token = tokenizer.Get();
            if (token.Type == HtmlTokenType.EndOfFile)
            {
                yield break;
            }

            if (token.Type == HtmlTokenType.StartTag)
            {
                // What's inside these is text up to their end tag. A document's builder would say so; here there is none.
                tokenizer.State = token.Name switch
                {
                    "script" => HtmlParseMode.Script,
                    "style" or "iframe" or "noembed" or "noframes" or "xmp" => HtmlParseMode.Rawtext,
                    "title" or "textarea" => HtmlParseMode.RCData,
                    _ => HtmlParseMode.PCData,
                };
            }

            yield return new HtmlPiece(token, token.Position.Index, Math.Min(tokenizer.InsertionPoint, html.Length));
        }
    }

    /// <summary>
    /// The text in HTML, entities decoded, with <paramref name="instead"/> saying what each tag becomes. Scripts and styles
    /// are left out, unless they never end: then it's text that mentions the tag.
    /// </summary>
    public static string Text(string html, Func<HtmlPiece, string> instead)
    {
        var text = new System.Text.StringBuilder();
        string? hidden = null;
        var held = "";
        foreach (var piece in Read(html))
        {
            if (hidden is not null && piece.IsText)
            {
                held += piece.Token.Data;
            }
            else if (piece.IsText)
            {
                text.Append(piece.Token.Data);
            }
            else if (piece.Token.Type is HtmlTokenType.StartTag or HtmlTokenType.EndTag)
            {
                hidden = piece.IsStart("script") || piece.IsStart("style") ? piece.Token.Name : null;
                held = "";
                text.Append(instead(piece));
            }
        }

        return text.Append(held).ToString();
    }
}
