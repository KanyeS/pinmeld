using System.Net;
using System.Text.Json;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>Reading data sources' answers safely: at most <see cref="MaxBytes"/>, and failures in words people understand.</summary>
internal static class AdapterHttp
{
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>Sends a request and reads its JSON answer. <paramref name="error"/> turns an error answer's JSON into a message, if it has one.</summary>
    public static async Task<JsonDocument> SendJsonAsync(
        HttpClient http, HttpRequestMessage request, CancellationToken ct, Func<JsonElement, string?>? error = null)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new DataSourceException($"Couldn't reach {request.RequestUri?.Host}: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DataSourceException($"{request.RequestUri?.Host} took too long to answer.");
        }

        using (response)
        {
            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                throw new DataSourceException("The answer is too big. Ask for a shorter time range or fewer series.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                {
                    throw new DataSourceException("The answer is too big. Ask for a shorter time range or fewer series.");
                }

                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            JsonDocument? json = null;
            try
            {
                json = await JsonDocument.ParseAsync(buffer, cancellationToken: ct);
            }
            catch (JsonException) when (!response.IsSuccessStatusCode)
            {
                // An error page, not JSON: the status says enough.
            }
            catch (JsonException)
            {
                throw new DataSourceException($"{request.RequestUri?.Host} didn't answer with JSON. Is the address right?");
            }

            if (response.IsSuccessStatusCode && json is not null)
            {
                return json;
            }

            using (json)
            {
                var message = json is not null ? error?.Invoke(json.RootElement) : null;
                throw new DataSourceException(message ?? response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The source refused the credentials. Check the token or password.",
                    HttpStatusCode.NotFound => "Not found. Check the address.",
                    HttpStatusCode.TooManyRequests => "The source says too many requests. Try again in a minute.",
                    _ => $"The source answered {(int)response.StatusCode} {response.ReasonPhrase}.",
                });
            }
        }
    }
}
