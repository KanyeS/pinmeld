using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pinmeld.Api.Features.DataSources.Adapters;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>A panel of a Grafana dashboard, ready to be a chart card (with <see cref="Query"/>) or a note (with <see cref="Text"/>).</summary>
internal sealed record ImportedPanel(string Title, string? Description, double X, double Y, double W, double H)
{
    /// <summary>The metric's query (<c>{"queries":[...]}</c>), for a chart.</summary>
    public JsonObject? Query { get; init; }

    /// <summary>line, area, bar, stat or table.</summary>
    public string? Chart { get; init; }

    public string? Unit { get; init; }

    /// <summary>A text panel's words, for a note.</summary>
    public string? Text { get; init; }
}

/// <param name="Range">The dashboard's time range as one of <see cref="TimeRange.Named"/>.</param>
/// <param name="Variables">The variables the queries were filled in with, as "name = value".</param>
/// <param name="Skipped">Panels that weren't imported, and why.</param>
internal sealed record ImportedDashboard(string Title, string Range, IReadOnlyList<ImportedPanel> Panels, IReadOnlyList<string> Variables, IReadOnlyList<string> Skipped);

/// <summary>
/// Turns a Grafana dashboard's JSON model into chart cards for a board: each panel's targets (with the dashboard's
/// variables filled in, as they were last saved, and its data source found) become one metric's query; its type picks the
/// chart; its place on Grafana's 24-column grid becomes its place on the board. Rows are dropped (a collapsed row's
/// panels are laid out as if it were open); text panels become notes; kinds Pinmeld can't draw are listed as skipped.
/// </summary>
internal static partial class GrafanaImport
{
    /// <summary>Board pixels per Grafana grid column, and per grid row (Grafana's are 30px plus a margin).</summary>
    public const double ColumnWidth = 50;
    public const double RowHeight = 40;
    public const double Gap = 12;
    public const double Left = 40;
    public const double Top = 40;
    public const int MaxPanels = 100;

    private static readonly Dictionary<string, string> Charts = new(StringComparer.Ordinal)
    {
        ["timeseries"] = "line", ["graph"] = "line", ["trend"] = "line", ["state-timeline"] = "line",
        ["barchart"] = "bar", ["histogram"] = "bar",
        ["stat"] = "stat", ["singlestat"] = "stat", ["gauge"] = "stat", ["bargauge"] = "stat",
        ["table"] = "table", ["table-old"] = "table", ["piechart"] = "table",
    };

    /// <summary>Grafana's unit ids, as the suffix Pinmeld shows; anything not here that's short is shown as it is.</summary>
    private static readonly Dictionary<string, string?> Units = new(StringComparer.Ordinal)
    {
        ["none"] = null, ["short"] = null, ["percentunit"] = null, ["locale"] = null, ["sishort"] = null,
        ["percent"] = "%", ["s"] = "s", ["ms"] = "ms", ["µs"] = "µs", ["ns"] = "ns", ["m"] = "min", ["h"] = "h", ["d"] = "d", ["dtdurations"] = "s",
        ["bytes"] = "B", ["decbytes"] = "B", ["bits"] = "b", ["decbits"] = "b", ["kbytes"] = "KiB", ["mbytes"] = "MiB", ["gbytes"] = "GiB",
        ["Bps"] = "B/s", ["binBps"] = "B/s", ["bps"] = "b/s", ["binbps"] = "b/s",
        ["reqps"] = "req/s", ["rps"] = "/s", ["ops"] = "ops/s", ["cps"] = "/s", ["wps"] = "writes/s", ["iops"] = "io/s", ["opm"] = "ops/min", ["rpm"] = "/min",
        ["celsius"] = "°C", ["fahrenheit"] = "°F", ["currencyUSD"] = "USD", ["currencyEUR"] = "EUR", ["currencyGBP"] = "GBP",
    };

    public static ImportedDashboard Convert(JsonElement dashboard, IReadOnlyList<GrafanaDataSource> sources)
    {
        var title = Text(dashboard, "title") is { Length: > 0 } t ? t.Trim() : "Grafana dashboard";
        var variables = Variables(dashboard, sources);
        var panels = new List<ImportedPanel>();
        var skipped = new List<string>();

        // Panels in reading order, with a collapsed row's own panels after it, pushing what's below down.
        var placed = new List<(JsonElement Panel, double Offset)>();
        var offset = 0d;
        foreach (var panel in Array(dashboard, "panels").OrderBy(p => Grid(p).Y).ThenBy(p => Grid(p).X))
        {
            if (Text(panel, "type") != "row")
            {
                placed.Add((panel, offset));
                continue;
            }

            var inside = Array(panel, "panels");
            if (inside.Count == 0)
            {
                continue;
            }

            var rowBottom = Grid(panel).Y + 1;
            foreach (var child in inside)
            {
                placed.Add((child, offset));
            }

            offset += Math.Max(0, inside.Max(c => Grid(c).Y + Grid(c).H) - rowBottom);
        }

        foreach (var (panel, shift) in placed)
        {
            var name = Text(panel, "title") is { Length: > 0 } pt ? pt.Trim() : $"Panel {(panel.TryGetProperty("id", out var id) ? id.GetRawText() : "")}".Trim();
            var type = Text(panel, "type") ?? "";
            if (panels.Count == MaxPanels)
            {
                skipped.Add($"{name}: a board takes at most {MaxPanels} of a dashboard's panels");
                continue;
            }

            var g = Grid(panel);
            var (x, y, w, h) = (Left + g.X * ColumnWidth, Top + (g.Y + shift) * RowHeight, g.W * ColumnWidth - Gap, g.H * RowHeight - Gap);
            var description = Text(panel, "description") is { Length: > 0 } d ? Clip(d.Trim(), 500) : null;
            if (type == "text")
            {
                var content = panel.TryGetProperty("options", out var options) ? Text(options, "content") : Text(panel, "content");
                if (!string.IsNullOrWhiteSpace(content))
                {
                    panels.Add(new ImportedPanel(name, null, x, y, w, h) { Text = Clip(Text(panel, "title") is { Length: > 0 } ? $"{name}\n\n{content.Trim()}" : content.Trim(), 5000) });
                }

                continue;
            }

            if (panel.TryGetProperty("libraryPanel", out _) && !panel.TryGetProperty("targets", out _))
            {
                skipped.Add($"{name}: a library panel (open it in Grafana and unlink it first)");
                continue;
            }

            if (!Charts.TryGetValue(type, out var chart))
            {
                skipped.Add($"{name}: Pinmeld can't draw a {type} panel");
                continue;
            }

            if (Query(panel, variables, sources) is not { } query)
            {
                skipped.Add($"{name}: its data source isn't one this token can use");
                continue;
            }

            panels.Add(new ImportedPanel(name, description, x, y, w, h)
            {
                Query = query, Chart = ChartOf(panel, chart), Unit = UnitOf(panel),
            });
        }

        return new ImportedDashboard(title, RangeOf(dashboard), panels, [.. variables.Values.Where(v => v.Shown is not null).Select(v => v.Shown!)], skipped);
    }

    /* ------------------------------------------------------------------ queries */

    private sealed record Variable(string Value, string? Shown, bool IsDataSource);

    /// <summary>The dashboard's variables with the values they were saved with (multi-values as a regex alternation).</summary>
    private static Dictionary<string, Variable> Variables(JsonElement dashboard, IReadOnlyList<GrafanaDataSource> sources)
    {
        var variables = new Dictionary<string, Variable>(StringComparer.Ordinal);
        if (!dashboard.TryGetProperty("templating", out var templating))
        {
            return variables;
        }

        foreach (var v in Array(templating, "list"))
        {
            if (Text(v, "name") is not { Length: > 0 } name || Text(v, "type") == "adhoc")
            {
                continue;
            }

            if (Text(v, "type") == "datasource")
            {
                var current = Values(v).FirstOrDefault(x => x != "$__all" && x != "default");
                var match = (current is null ? null : sources.FirstOrDefault(s => s.Uid == current || s.Name == current))
                    ?? sources.Where(s => string.Equals(s.Type, Text(v, "query"), StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.IsDefault).FirstOrDefault();
                if (match is not null)
                {
                    variables[name] = new Variable(match.Uid, null, true);
                }

                continue;
            }

            var values = Values(v);
            string value;
            if (values.Count == 0 || values.Contains("$__all"))
            {
                value = Text(v, "allValue") is { Length: > 0 } all ? all : ".*";
                variables[name] = new Variable(value, $"{name} = All", false);
                continue;
            }

            value = values.Count == 1 ? values[0] : "(" + string.Join('|', values.Select(RegexEscape)) + ")";
            variables[name] = new Variable(value, $"{name} = {string.Join(", ", values)}", false);
        }

        return variables;
    }

    private static List<string> Values(JsonElement variable)
    {
        if (!variable.TryGetProperty("current", out var current) || !current.TryGetProperty("value", out var value))
        {
            return Text(variable, "query") is { Length: > 0 } q && Text(variable, "type") is "constant" or "textbox" ? [q] : [];
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => [value.GetString()!],
            JsonValueKind.Array => [.. value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)],
            _ => [],
        };
    }

    /// <summary>A panel's visible targets, each with its data source found and variables filled in; null if any data source can't be found.</summary>
    private static JsonObject? Query(JsonElement panel, Dictionary<string, Variable> variables, IReadOnlyList<GrafanaDataSource> sources)
    {
        var panelSource = panel.TryGetProperty("datasource", out var pds) ? pds : default;
        var queries = new JsonArray();
        foreach (var target in Array(panel, "targets").Take(GrafanaAdapter.MaxQueries))
        {
            if (target.TryGetProperty("hide", out var hide) && hide.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var own = target.TryGetProperty("datasource", out var tds) && tds.ValueKind != JsonValueKind.Null ? tds : panelSource;
            if (IsMixed(own))
            {
                own = default;
            }

            if (Find(own, variables, sources) is not { } source)
            {
                return null;
            }

            var node = Fill(JsonNode.Parse(target.GetRawText())!, variables)!.AsObject();
            node["datasource"] = new JsonObject { ["uid"] = source.Uid, ["type"] = source.Type };
            queries.Add(node);
        }

        return queries.Count == 0 ? null : new JsonObject { ["queries"] = queries };
    }

    private static bool IsMixed(JsonElement ds) =>
        ds.ValueKind == JsonValueKind.Object && Text(ds, "uid") == "-- Mixed --" || ds.ValueKind == JsonValueKind.String && ds.GetString() == "-- Mixed --";

    /// <summary>The data source a panel or target names: by uid or name, through a variable, or Grafana's default when it names none.</summary>
    private static GrafanaDataSource? Find(JsonElement ds, Dictionary<string, Variable> variables, IReadOnlyList<GrafanaDataSource> sources)
    {
        var key = ds.ValueKind switch
        {
            JsonValueKind.Object => Text(ds, "uid"),
            JsonValueKind.String => ds.GetString(),
            _ => null,
        };
        if (string.IsNullOrEmpty(key) || key == "default")
        {
            var type = ds.ValueKind == JsonValueKind.Object ? Text(ds, "type") : null;
            return sources.Where(s => type is null || string.Equals(s.Type, type, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.IsDefault).FirstOrDefault();
        }

        if (VariableName().Match(key) is { Success: true } m)
        {
            var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (variables.TryGetValue(name, out var v) && v.IsDataSource)
            {
                key = v.Value;
            }
            else
            {
                // An exported dashboard's ${DS_PROMETHEUS}: any data source of the type it says.
                var type = ds.ValueKind == JsonValueKind.Object ? Text(ds, "type") : null;
                return type is null ? null
                    : sources.Where(s => string.Equals(s.Type, type, StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.IsDefault).FirstOrDefault();
            }
        }

        return sources.FirstOrDefault(s => s.Uid == key) ?? sources.FirstOrDefault(s => s.Name == key);
    }

    /// <summary>Every string in the target with <c>$name</c>, <c>${name}</c>, <c>${name:format}</c> and <c>[[name]]</c> filled in (Grafana's own <c>$__</c> ones are left).</summary>
    private static JsonNode? Fill(JsonNode? node, Dictionary<string, Variable> variables)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    obj[key] = Fill(obj[key]?.DeepClone(), variables);
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    array[i] = Fill(array[i]?.DeepClone(), variables);
                }

                return array;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(Interpolate(value.GetValue<string>(), variables));
            default:
                return node;
        }
    }

    internal static string Interpolate(string text, IReadOnlyDictionary<string, string> values) =>
        Reference().Replace(text, m =>
        {
            var name = m.Groups["a"].Success ? m.Groups["a"].Value : m.Groups["b"].Success ? m.Groups["b"].Value : m.Groups["c"].Value;
            return !name.StartsWith("__", StringComparison.Ordinal) && values.TryGetValue(name, out var v) ? v : m.Value;
        });

    private static string Interpolate(string text, Dictionary<string, Variable> variables) =>
        Interpolate(text, variables.Where(v => !v.Value.IsDataSource).ToDictionary(v => v.Key, v => v.Value.Value, StringComparer.Ordinal));

    private static string RegexEscape(string value)
    {
        var escaped = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (@"\.+*?()|[]{}^$".Contains(c))
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }

    /* ------------------------------------------------------------------ looks */

    private static string ChartOf(JsonElement panel, string chart)
    {
        if (Text(panel, "type") == "timeseries" && panel.TryGetProperty("fieldConfig", out var fc) && fc.TryGetProperty("defaults", out var defaults)
            && defaults.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.Object)
        {
            if (Text(custom, "drawStyle") == "bars")
            {
                return "bar";
            }

            if (custom.TryGetProperty("fillOpacity", out var fill) && fill.ValueKind == JsonValueKind.Number && fill.GetDouble() > 0)
            {
                return "area";
            }
        }

        if (Text(panel, "type") == "graph" && panel.TryGetProperty("bars", out var bars) && bars.ValueKind == JsonValueKind.True)
        {
            return "bar";
        }

        return chart;
    }

    private static string? UnitOf(JsonElement panel)
    {
        var unit = panel.TryGetProperty("fieldConfig", out var fc) && fc.TryGetProperty("defaults", out var d) ? Text(d, "unit") : null;
        if (unit is null && panel.TryGetProperty("yaxes", out var axes) && axes.ValueKind == JsonValueKind.Array && axes.GetArrayLength() > 0)
        {
            unit = Text(axes[0], "format");
        }

        if (string.IsNullOrEmpty(unit))
        {
            return null;
        }

        if (Units.TryGetValue(unit, out var known))
        {
            return known;
        }

        // Grafana's custom units: "suffix:req" and "prefix:$" (shown after, as Pinmeld does).
        var colon = unit.IndexOf(':', StringComparison.Ordinal);
        var shown = colon >= 0 ? unit[(colon + 1)..] : unit;
        return shown.Length is > 0 and <= 16 ? shown : null;
    }

    /// <summary>The dashboard's time range if it ends now, as the nearest range Pinmeld offers that covers it; else 24h.</summary>
    private static string RangeOf(JsonElement dashboard)
    {
        if (!dashboard.TryGetProperty("time", out var time) || Text(time, "to") is not ("now" or null) || Text(time, "from") is not { } from
            || !from.StartsWith("now-", StringComparison.Ordinal) || TimeRange.Parse(from[4..].Split('/')[0]) is not { } length)
        {
            return "24h";
        }

        return TimeRange.Named.FirstOrDefault(n => TimeRange.Parse(n) >= length) ?? TimeRange.Named[^1];
    }

    /* ------------------------------------------------------------------ JSON */

    private readonly record struct GridPos(double X, double Y, double W, double H);

    private static GridPos Grid(JsonElement panel)
    {
        if (!panel.TryGetProperty("gridPos", out var g) || g.ValueKind != JsonValueKind.Object)
        {
            return new GridPos(0, 0, 12, 8);
        }

        double Get(string name, double fallback) => g.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
        var w = Math.Clamp(Get("w", 12), 2, 24);
        return new GridPos(Math.Clamp(Get("x", 0), 0, 24 - w), Math.Max(0, Get("y", 0)), w, Math.Clamp(Get("h", 8), 2, 60));
    }

    private static List<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? [.. a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)]
            : [];

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Clip(string text, int length) => text.Length > length ? text[..length] : text;

    [GeneratedRegex(@"^\$\{?([A-Za-z0-9_]+)\}?$|^\[\[([A-Za-z0-9_]+)\]\]$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VariableName();

    [GeneratedRegex(@"\$\{(?<a>[A-Za-z0-9_]+)(?::[^}]*)?\}|\[\[(?<b>[A-Za-z0-9_]+)(?::[^\]]*)?\]\]|\$(?<c>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Reference();
}
