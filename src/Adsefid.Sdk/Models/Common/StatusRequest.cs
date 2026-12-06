using System.Text.Json.Serialization;
using Adsefid.Sdk.Http;

namespace Adsefid.Sdk.Models.Common;

internal sealed class StatusRequest
{
    public static StatusRequest Create(IReadOnlyCollection<Guid>? messageIds, IReadOnlyCollection<string>? localIds)
    {
        var ids = messageIds is { Count: > 0 } ? messageIds.Distinct().ToArray() : null;
        var locals = localIds is { Count: > 0 } ? localIds.Distinct(StringComparer.Ordinal).ToArray() : null;

        Validation.RequireAtLeastOne(
            ids is not null,
            locals is not null,
            "At least one of 'messageIds' or 'localIds' is required.");
        Validation.RequireCombinedCountAtMost(
            ids?.Length ?? 0,
            locals?.Length ?? 0,
            Limits.CombinedStatusIdsMax,
            "The combined count of 'messageIds' and 'localIds' must not exceed 2000.");

        return new StatusRequest { MessageIds = ids, LocalIds = locals };
    }

    [JsonPropertyName("message_ids")]
    public IReadOnlyCollection<Guid>? MessageIds { get; init; }

    [JsonPropertyName("local_ids")]
    public IReadOnlyCollection<string>? LocalIds { get; init; }
}
