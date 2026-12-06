using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Adsefid.Sdk.Enums;
using Adsefid.Sdk.Exceptions;
using Adsefid.Sdk.Json;
using Adsefid.Sdk.Models.Common;

namespace Adsefid.Sdk.Http;

internal sealed class RequestExecutor(HttpClient httpClient, Uri baseUri, string apiKey, string userAgent)
{
    internal static readonly HttpMethod Query = new("QUERY");

    private readonly string _basePath = baseUri.AbsolutePath.TrimEnd('/');
    private readonly string _baseUrl = baseUri.GetLeftPart(UriPartial.Authority) + baseUri.AbsolutePath.TrimEnd('/');

    private const WebServiceResponseCode UnknownResponseCode = (WebServiceResponseCode)(-1);

    public Task<TData> GetAsync<TData>(
        string requestUri,
        JsonTypeInfo<ResponseEnvelope<TData>> responseTypeInfo,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, requestUri, contentFactory: null, responseTypeInfo, cancellationToken);

    public Task<TData> SendJsonAsync<TRequest, TData>(
        HttpMethod method,
        string requestUri,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<ResponseEnvelope<TData>> responseTypeInfo,
        CancellationToken cancellationToken) =>
        SendAsync(
            method,
            requestUri,
            () => JsonContent.Create(body, requestTypeInfo),
            responseTypeInfo,
            cancellationToken);

    public Task<TData> PostMultipartAsync<TData>(
        string requestUri,
        MultipartFormDataContent content,
        JsonTypeInfo<ResponseEnvelope<TData>> responseTypeInfo,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, requestUri, () => content, responseTypeInfo, cancellationToken);

    private async Task<TData> SendAsync<TData>(
        HttpMethod method,
        string requestUri,
        Func<HttpContent>? contentFactory,
        JsonTypeInfo<ResponseEnvelope<TData>> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        if (method == HttpMethod.Get && _basePath.Length + requestUri.Length > Limits.RequestTargetMaxLength)
        {
            throw new AdsefidValidationException(
                $"The request URL is {_basePath.Length + requestUri.Length} characters long, over the {Limits.RequestTargetMaxLength} the service accepts; send fewer ids per call.");
        }

        // Concatenate rather than resolve: a rooted relative URI would discard the base path.
        using var request = new HttpRequestMessage(method, new Uri(_baseUrl + requestUri));
        request.Headers.Add("X-API-KEY", apiKey);
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        request.Headers.Accept.ParseAdd("application/json");
        if (contentFactory is not null)
        {
            request.Content = contentFactory();
        }

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new AdsefidTransportException("A transport-level error occurred while calling the adsefid.com API.", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AdsefidTransportException("The request to the adsefid.com API timed out.", ex);
        }

        using (response)
        {
            byte[] responseBody;
            try
            {
                responseBody = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                throw new AdsefidTransportException("Failed to read the adsefid.com API response body.", ex);
            }

            var httpStatusCode = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                return ParseSuccess(responseBody, responseTypeInfo, httpStatusCode);
            }

            var errorPayload = TryReadError(responseBody);
            if (errorPayload is not null)
            {
                throw CreateApiException(httpStatusCode, errorPayload);
            }

            if (httpStatusCode == 429)
            {
                throw new AdsefidRateLimitException(WebServiceResponseCode.RequestLimitReached, "RATE_LIMITED", httpStatusCode, null);
            }

            throw new AdsefidApiException(UnknownResponseCode, "UNKNOWN_ERROR", httpStatusCode, null);
        }
    }

    // A 2xx body is parsed once, as the typed success envelope. Only when that does not yield a
    // success payload is the body re-read as an error envelope, so the happy path never parses twice.
    private static TData ParseSuccess<TData>(
        byte[] responseBody,
        JsonTypeInfo<ResponseEnvelope<TData>> responseTypeInfo,
        int httpStatusCode)
    {
        ResponseEnvelope<TData>? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(responseBody, responseTypeInfo);
        }
        catch (JsonException ex)
        {
            if (TryReadError(responseBody) is { } errorPayload)
            {
                throw CreateApiException(httpStatusCode, errorPayload);
            }

            throw new AdsefidTransportException("Failed to deserialize a successful adsefid.com API response.", ex);
        }

        if (envelope is null || envelope.Status != "success" || envelope.Data is null)
        {
            if (TryReadError(responseBody) is { } errorPayload)
            {
                throw CreateApiException(httpStatusCode, errorPayload);
            }

            throw new AdsefidTransportException("The adsefid.com API returned an unexpected response shape.");
        }

        if (ResponseGuard.FindMissing(envelope.Data) is { } missing)
        {
            throw new AdsefidTransportException($"The adsefid.com API response is missing required field '{missing}'.");
        }

        return envelope.Data;
    }

    private static ApiErrorPayload? TryReadError(byte[] responseBody)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize(responseBody, AdsefidJsonContext.Default.ErrorEnvelope);
            return envelope?.Status == "error" && envelope.Error?.Name is not null ? envelope.Error : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AdsefidApiException CreateApiException(int httpStatusCode, ApiErrorPayload errorPayload)
    {
        var code = (WebServiceResponseCode)errorPayload.Code;
        if (code is WebServiceResponseCode.MessageLimitReached or WebServiceResponseCode.RequestLimitReached
            || httpStatusCode == 429)
        {
            return new AdsefidRateLimitException(code, errorPayload.Name, httpStatusCode, errorPayload.Details);
        }

        return new AdsefidApiException(code, errorPayload.Name, httpStatusCode, errorPayload.Details);
    }
}
