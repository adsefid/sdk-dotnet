# Changelog

## Unreleased

### Breaking
- `TemplateState` and `TemplateParameterType` are now `readonly record struct` values with static
  members instead of enums. An unknown wire value is preserved in `.Value` instead of throwing, and an
  unrecognized template parameter type is no longer dropped from `UserTemplate.Parameters`.
- `ResponseEnvelope<T>`, `ErrorEnvelope` and `ApiErrorPayload` are now internal.
- `EnablePackageValidation` is on for both packages.

### Fixed
- An `ApiKey` containing a line break throws `AdsefidValidationException` at construction instead of a
  `FormatException` on the first request.
- `AdsefidClient` keeps a path in `BaseUrl` (for example `https://host/webservice/api`); it was
  dropped before, so every call returned 404.
- Status lookups use `QUERY` with JSON arrays, and a GET whose path and query pass 8,000
  characters throws `AdsefidValidationException` instead of reaching the gateway's HTML 414.
- `WebhookVerifier` rejects an empty signing key and any malformed signature as
  `AdsefidWebhookVerificationException`.
- `UploadFileAsync` no longer disposes the caller's stream, and an invalid `contentType` throws
  `AdsefidValidationException` instead of `FormatException`.
- A `local_id` with a trailing line feed (for example `"order1\n"`) is rejected locally; the pattern
  used `$`, which also matches before a final `\n`.
- A `BaseUrl` containing a query string or fragment throws `AdsefidValidationException` instead of
  producing malformed request URLs.
- A `null` in a required response field (a string, list, dictionary or list item) throws
  `AdsefidTransportException` instead of reaching the caller as a `NullReferenceException`; webhook
  payloads with a `null` `version`, `data` or required item field throw
  `AdsefidWebhookVerificationException`.
- An error envelope whose `error.name` is `null` is not treated as an error envelope: a non-2xx
  response maps to `-1` / `UNKNOWN_ERROR` (or `2036` / `RATE_LIMITED` for a 429) and a 2xx response
  throws `AdsefidTransportException`.
- `UploadFileAsync` rejects a `fileName` containing CR, LF or NUL with `AdsefidValidationException`.

### Added
- Both packages now target `net8.0`, `net10.0` and `net11.0`; examples run on `net10.0`.
- `MessengerResource.MaxFileBytes`; seekable uploads above 15 MiB are rejected before sending.
- Request and response bodies are handled as UTF-8 bytes; webhook verification does not allocate.
- The shared default `HttpClient` recycles pooled connections every two minutes.
- `make test` builds first, so it never runs stale binaries.
