using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Soenneker.Utils.Yaml.Abstract;

namespace Soenneker.Fdic.Runners.OpenApiClient.Utils;

internal sealed class ReferenceSource(ILogger<ReferenceSource> logger, IConfiguration configuration, IYamlUtil yaml)
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        DefaultRequestHeaders =
        {
            { "Accept", "application/json, application/yaml, text/yaml, */*" }
        },
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 32 * 1024 * 1024
    };

    internal async Task<JsonObject> Load(CancellationToken token)
    {
        var endpoint = new Uri(configuration["Fdic:ClientGenerationUrl"] ?? "https://api.fdic.gov/banks/docs/swagger.yaml");
        JsonObject spec = Parse(await Get(endpoint, token));
        foreach (var entry in spec["components"]!["schemas"]!.AsObject())
        {
            if (entry.Value is not JsonObject schema || schema["allOf"] is not JsonArray { Count: 1 } parts ||
                parts[0]?["$ref"]?.ToString() is not string relative || relative.StartsWith('#'))
                continue;
            if (!System.Text.RegularExpressions.Regex.IsMatch(relative, @"^[a-zA-Z0-9_-]+\.ya?ml$"))
                throw new InvalidDataException("Only sibling FDIC schema files are permitted.");
            var fragment = Parse(await Get(new Uri(endpoint, relative), token));
            if (fragment["properties"] is not JsonObject {Count: > 0})
                throw new InvalidDataException($"Incomplete schema {relative}.");
            NormalizeFields(fragment);
            schema.Remove("allOf");
            foreach (var (key, value) in fragment)
                schema[key] = value?.DeepClone();
        }
        return spec;
    }

    private static void NormalizeFields(JsonObject schema)
    {
        if (schema["notes"] is JsonValue notes && schema.Remove("notes"))
            schema["x-notes"] = notes;
        if (schema["items"] is JsonObject item)
            NormalizeFields(item);
        if (schema["properties"] is not JsonObject properties)
            return;
        // A few bank fields are declared beside the properties object.
        foreach (var (key, value) in System.Linq.Enumerable.ToArray(schema))
            if (key != "properties" && key.Length > 0 && key == key.ToUpperInvariant() && value is JsonObject field &&
                field["type"] != null && !properties.ContainsKey(key) && schema.Remove(key))
                properties[key] = field;
        foreach (var field in properties)
            if (field.Value is JsonObject child)
                NormalizeFields(child);
    }

    internal JsonObject Parse(string text)
    {
        // Accept either representation if the provider changes the content type.
        string input = text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        string? json = input.StartsWith('{') ? input : yaml.YamlToJson(input);
        if (string.IsNullOrEmpty(json) || JsonNode.Parse(json) is not JsonObject spec)
            throw new InvalidDataException("Expected an OpenAPI object.");
        if (spec["servers"]?[0]?["url"]?.ToString() == "/banks")
            spec["servers"]![0]!["url"] = "https://api.fdic.gov/banks";
        return spec;
    }

    private async Task<string> Get(Uri uri, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            TimeSpan delay = TimeSpan.FromSeconds(Math.Pow(2, attempt) + Random.Shared.NextDouble());
            try
            {
                using HttpResponseMessage response = await Client.GetAsync(uri, token);
                if (response.Headers.RetryAfter is { } retry)
                    delay = retry.Delta ?? retry.Date - DateTimeOffset.UtcNow ?? delay;
                response.EnsureSuccessStatusCode();
                string text = await response.Content.ReadAsStringAsync(token);
                if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('<'))
                    throw new InvalidDataException($"Incomplete documentation at {uri}.");
                return text;
            }
            catch (Exception e) when (attempt < 4 && !token.IsCancellationRequested && e is
                (HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError }
                or TaskCanceledException or InvalidDataException))
            {
                if (delay > TimeSpan.FromMinutes(2))
                    throw;
                logger.LogWarning(e, "Retrying {Page} after attempt {Attempt}", uri, attempt);
                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1), token);
            }
        }
    }
}








