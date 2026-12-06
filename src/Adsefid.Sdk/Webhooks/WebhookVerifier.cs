using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Adsefid.Sdk.Exceptions;
using Adsefid.Sdk.Http;
using Adsefid.Sdk.Json;

namespace Adsefid.Sdk.Webhooks;

/// <summary>Verifies and parses incoming adsefid.com webhook deliveries.</summary>
public static class WebhookVerifier
{
    private const string SignaturePrefix = "v1=";
    private static readonly TimeSpan DefaultMaxAge = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Verifies the signature and timestamp of a webhook request and parses its payload. The
    /// signature is HMAC-SHA256 over <c>"{timestamp}.{rawBody}"</c> using <paramref name="secret"/>,
    /// Base64-encoded directly (no hex intermediate step), and compared with
    /// <see cref="System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/> for
    /// constant-time comparison.
    /// </summary>
    /// <param name="rawBody">The exact, unmodified request body bytes as received. Re-serializing or reformatting the body before calling this method breaks signature verification.</param>
    /// <param name="signatureHeader">The value of the <see cref="WebhookHeaderNames.Signature"/> header.</param>
    /// <param name="timestampHeader">The value of the <see cref="WebhookHeaderNames.Timestamp"/> header.</param>
    /// <param name="secret">
    /// Your webhook signing secret exactly as shown in your adsefid.com panel: the Base64 encoding
    /// of 32 random bytes. The service signs with those decoded bytes, so the value is Base64-decoded
    /// here before it is used as an HMAC key. Use the overload taking a <see cref="ReadOnlySpan{T}"/>
    /// key if you already hold the decoded key.
    /// </param>
    /// <param name="maxAge">Maximum allowed age of the timestamp, in either direction. Defaults to 5 minutes.</param>
    /// <returns>
    /// The parsed event as one of <see cref="ReceiveWebhookEvent"/>, <see cref="StatusWebhookEvent"/>,
    /// or <see cref="MessengerStatusWebhookEvent"/>, depending on the payload's <c>type</c>.
    /// </returns>
    /// <exception cref="AdsefidWebhookVerificationException">
    /// The secret is not valid Base64; the timestamp is not a valid Unix timestamp or is older than
    /// <paramref name="maxAge"/>; the signature is missing its <c>"v1="</c> prefix or does not
    /// match; or the payload is not valid JSON in the expected shape, including an unrecognized
    /// <c>type</c>.
    /// </exception>
    public static WebhookEvent VerifyAndParse(
        ReadOnlySpan<byte> rawBody,
        string signatureHeader,
        string timestampHeader,
        string secret,
        TimeSpan? maxAge = null)
    {
        ArgumentNullException.ThrowIfNull(secret);

        var key = new byte[((secret.Length + 3) / 4) * 3];
        if (!Convert.TryFromBase64String(secret.Trim(), key, out var keyLength) || keyLength == 0)
        {
            throw new AdsefidWebhookVerificationException(
                "The webhook secret is not valid Base64. Use the secret exactly as shown in your adsefid.com panel, or call the overload taking the decoded key.");
        }

        return VerifyAndParse(rawBody, signatureHeader, timestampHeader, key.AsSpan(0, keyLength), maxAge);
    }

    /// <summary>
    /// Verifies and parses a webhook request using an already-decoded signing key, skipping the
    /// Base64 step. Use this when you store the decoded key yourself, for example in a secret store.
    /// </summary>
    /// <param name="rawBody">The exact, unmodified request body bytes as received.</param>
    /// <param name="signatureHeader">The value of the <see cref="WebhookHeaderNames.Signature"/> header.</param>
    /// <param name="timestampHeader">The value of the <see cref="WebhookHeaderNames.Timestamp"/> header.</param>
    /// <param name="key">The decoded HMAC key: the raw bytes the panel's Base64 secret encodes.</param>
    /// <param name="maxAge">Maximum allowed age of the timestamp, in either direction. Defaults to 5 minutes.</param>
    /// <inheritdoc cref="VerifyAndParse(ReadOnlySpan{byte}, string, string, string, TimeSpan?)" path="/returns|/exception"/>
    public static WebhookEvent VerifyAndParse(
        ReadOnlySpan<byte> rawBody,
        string signatureHeader,
        string timestampHeader,
        ReadOnlySpan<byte> key,
        TimeSpan? maxAge = null)
    {
        ArgumentNullException.ThrowIfNull(signatureHeader);
        ArgumentNullException.ThrowIfNull(timestampHeader);

        if (key.IsEmpty)
        {
            throw new AdsefidWebhookVerificationException("The webhook signing key is empty.");
        }

        if (!long.TryParse(timestampHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestampSeconds))
        {
            throw new AdsefidWebhookVerificationException("The webhook timestamp header is not a valid Unix timestamp.");
        }

        if (!signatureHeader.StartsWith(SignaturePrefix, StringComparison.Ordinal))
        {
            throw new AdsefidWebhookVerificationException("The webhook signature header is missing the 'v1=' prefix.");
        }

        var providedSignature = signatureHeader.AsSpan(SignaturePrefix.Length);

        // Signature first, then freshness: the sibling SDKs check in this order, so the same
        // request reports the same failure everywhere.
        if (!SignatureMatches(providedSignature, timestampSeconds, rawBody, key))
        {
            throw new AdsefidWebhookVerificationException("The webhook signature is invalid.");
        }

        var effectiveMaxAge = maxAge ?? DefaultMaxAge;
        DateTimeOffset timestampAsOf;
        try
        {
            timestampAsOf = DateTimeOffset.FromUnixTimeSeconds(timestampSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new AdsefidWebhookVerificationException("The webhook timestamp is outside the supported range.");
        }

        if ((DateTimeOffset.UtcNow - timestampAsOf).Duration() > effectiveMaxAge)
        {
            throw new AdsefidWebhookVerificationException("The webhook timestamp is outside the allowed max age.");
        }

        RawWebhookEnvelope envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(rawBody, AdsefidJsonContext.Default.RawWebhookEnvelope)
                ?? throw new AdsefidWebhookVerificationException("The webhook payload is empty or malformed.");
        }
        catch (JsonException)
        {
            throw new AdsefidWebhookVerificationException("The webhook payload could not be parsed as JSON.");
        }

        if (envelope.Version is null)
        {
            throw new AdsefidWebhookVerificationException("The webhook payload is missing required field 'version'.");
        }

        return envelope.Type switch
        {
            WebhookEventTypes.Receive => new ReceiveWebhookEvent
            {
                Id = envelope.Id,
                Type = envelope.Type,
                OccurredAt = envelope.OccurredAt,
                Attempt = envelope.Attempt,
                Version = envelope.Version,
                Data = DeserializeData(envelope.Data, AdsefidJsonContext.Default.ListReceivedMessageItem),
            },
            WebhookEventTypes.Status => new StatusWebhookEvent
            {
                Id = envelope.Id,
                Type = envelope.Type,
                OccurredAt = envelope.OccurredAt,
                Attempt = envelope.Attempt,
                Version = envelope.Version,
                Data = DeserializeData(envelope.Data, AdsefidJsonContext.Default.ListStatusUpdateItem),
            },
            WebhookEventTypes.MessengerStatus => new MessengerStatusWebhookEvent
            {
                Id = envelope.Id,
                Type = envelope.Type,
                OccurredAt = envelope.OccurredAt,
                Attempt = envelope.Attempt,
                Version = envelope.Version,
                Data = DeserializeData(envelope.Data, AdsefidJsonContext.Default.ListStatusUpdateItem),
            },
            _ => throw new AdsefidWebhookVerificationException($"Unsupported webhook event type '{envelope.Type}'."),
        };
    }

    /// <summary>
    /// Convenience overload for a body already decoded to a <see cref="string"/>. The string is
    /// re-encoded as UTF-8 before signing, which round-trips exactly for any body the service sends.
    /// Prefer the <see cref="ReadOnlySpan{T}"/> overload when you have the raw bytes.
    /// </summary>
    /// <inheritdoc cref="VerifyAndParse(ReadOnlySpan{byte}, string, string, string, TimeSpan?)" path="/param|/returns|/exception"/>
    public static WebhookEvent VerifyAndParse(
        string rawBody,
        string signatureHeader,
        string timestampHeader,
        string secret,
        TimeSpan? maxAge = null)
    {
        ArgumentNullException.ThrowIfNull(rawBody);
        return VerifyAndParse(Encoding.UTF8.GetBytes(rawBody), signatureHeader, timestampHeader, secret, maxAge);
    }

    /// <summary>
    /// Convenience overload for a body already decoded to a <see cref="string"/> and an
    /// already-decoded signing key.
    /// </summary>
    /// <inheritdoc cref="VerifyAndParse(ReadOnlySpan{byte}, string, string, ReadOnlySpan{byte}, TimeSpan?)" path="/param|/returns|/exception"/>
    public static WebhookEvent VerifyAndParse(
        string rawBody,
        string signatureHeader,
        string timestampHeader,
        ReadOnlySpan<byte> key,
        TimeSpan? maxAge = null)
    {
        ArgumentNullException.ThrowIfNull(rawBody);
        return VerifyAndParse(Encoding.UTF8.GetBytes(rawBody), signatureHeader, timestampHeader, key, maxAge);
    }

    private static List<T> DeserializeData<T>(JsonElement data, JsonTypeInfo<List<T>> typeInfo)
    {
        List<T>? items;
        try
        {
            items = data.Deserialize(typeInfo);
        }
        catch (JsonException)
        {
            throw new AdsefidWebhookVerificationException("The webhook payload 'data' field could not be parsed.");
        }

        if (items is null)
        {
            throw new AdsefidWebhookVerificationException("The webhook payload is missing required field 'data'.");
        }

        if (ResponseGuard.FindMissing(items) is { } missing)
        {
            throw new AdsefidWebhookVerificationException($"The webhook payload is missing required field '{missing}'.");
        }

        return items;
    }

    private static bool SignatureMatches(
        ReadOnlySpan<char> providedSignature,
        long timestampSeconds,
        ReadOnlySpan<byte> rawBody,
        ReadOnlySpan<byte> key)
    {
        Span<byte> expected = stackalloc byte[HMACSHA256.HashSizeInBytes];
        Span<byte> prefix = stackalloc byte[32];
        timestampSeconds.TryFormat(prefix, out var prefixLength, default, CultureInfo.InvariantCulture);
        prefix[prefixLength++] = (byte)'.';

        using (var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key))
        {
            hmac.AppendData(prefix[..prefixLength]);
            hmac.AppendData(rawBody);
            hmac.GetHashAndReset(expected);
        }

        Span<byte> provided = stackalloc byte[HMACSHA256.HashSizeInBytes];
        return Convert.TryFromBase64Chars(providedSignature, provided, out var providedLength)
            && providedLength == expected.Length
            && CryptographicOperations.FixedTimeEquals(provided, expected);
    }
}
