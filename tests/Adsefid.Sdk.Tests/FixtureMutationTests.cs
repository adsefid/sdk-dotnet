using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Adsefid.Sdk.Exceptions;
using Adsefid.Sdk.Messenger.Models;
using Adsefid.Sdk.Models.Common;
using Adsefid.Sdk.Sms.Models;
using Adsefid.Sdk.Tests.Infrastructure;
using Adsefid.Sdk.Webhooks;
using Xunit;

namespace Adsefid.Sdk.Tests;

public sealed class FixtureMutationTests
{
    private enum Expect
    {
        Any,
        Raise,
        Succeed,
    }

    private enum Rule
    {
        Required,
        Nullable,
        NullableKeyRequired,
        AbsentOk,
        FreeForm,
    }

    private sealed record Variant(string Name, byte[] Body, Expect Expectation);

    private static readonly string[] NullableKeys =
        ["local_id", "send_time", "delivery_time", "expiry_date", "company_name", "email", "phone", "description"];

    private static readonly string[] AbsentOkKeys = ["line_selector"];

    private static readonly string[] DictionaryPaths = ["data.counts", "data.parameters", "data.items[].parameters"];

    private static readonly Guid Profile = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<string, Func<AdsefidClient, Task>> Calls =
        new Dictionary<string, Func<AdsefidClient, Task>>
        {
            ["cancel.partial_success.json"] = c => c.Sms.CancelAsync(new CancelSmsRequest { LocalIds = ["a"] }),
            ["messenger.cancel.success.json"] = c => c.Messenger.CancelAsync(new CancelMessengerRequest { LocalIds = ["a"] }),
            ["messenger.get_status.success.json"] = c => c.Messenger.GetStatusAsync(localIds: ["a"]),
            ["messenger.send_bulk.partial_success.json"] = c => SendBulkMessenger(c),
            ["messenger.send_bulk.success.json"] = c => SendBulkMessenger(c),
            ["messenger.send_p2p.partial_success.json"] = c => SendP2PMessenger(c),
            ["messenger.send_p2p.success.json"] = c => SendP2PMessenger(c),
            ["messenger.send_single.success.json"] = c => c.Messenger.SendSingleAsync(
                new SendSingleMessengerRequest { Message = "m", Receptor = "r", Profile = Profile }),
            ["messenger.send_template.success.json"] = c => c.Messenger.SendTemplateAsync(
                new SendTemplateMessengerRequest
                {
                    TemplateId = "t",
                    Parameters = new Dictionary<string, TemplateParameterValue>(),
                    Receptor = "r",
                    Profile = Profile,
                }),
            ["messenger.upload_file.success.json"] = c => c.Messenger.UploadFileAsync(new MemoryStream([1]), "a.png", "image/png"),
            ["sms.cancel.success.json"] = c => c.Sms.CancelAsync(new CancelSmsRequest { LocalIds = ["a"] }),
            ["sms.get_received.success.json"] = c => c.Sms.GetReceivedAsync("3000"),
            ["sms.get_status.live.json"] = c => c.Sms.GetStatusAsync(localIds: ["a"]),
            ["sms.get_status.success.json"] = c => c.Sms.GetStatusAsync(localIds: ["a"]),
            ["sms.send_bulk.partial_success.json"] = c => c.Sms.SendBulkAsync(
                new SendBulkSmsRequest { Receptors = [new BulkSmsReceptor { Receptor = "r" }], Message = "m", LineNumber = "3000" }),
            ["sms.send_p2p.partial_success.json"] = c => c.Sms.SendP2PAsync(
                new SendP2PSmsRequest { Messages = [new P2PSmsMessage { Receptor = "r", Message = "m" }], LineNumber = "3000" }),
            ["sms.send_single.success.json"] = c => c.Sms.SendSingleAsync(
                new SendSingleSmsRequest { Receptor = "r", LineNumber = "3000", Message = "m" }),
            ["sms.send_template.live.json"] = c => SendTemplateSms(c),
            ["sms.send_template.success.json"] = c => SendTemplateSms(c),
            ["user.get_info.live.json"] = c => c.User.GetInfoAsync(),
            ["user.get_info.success.json"] = c => c.User.GetInfoAsync(),
            ["user.get_lines.success.json"] = c => c.User.GetLinesAsync(),
            ["user.get_profiles.success.json"] = c => c.User.GetProfilesAsync(),
            ["user.get_templates.live.json"] = c => c.User.GetTemplatesAsync(),
            ["user.get_templates.success.json"] = c => c.User.GetTemplatesAsync(),
            ["user.get_templates.unknown_type.json"] = c => c.User.GetTemplatesAsync(),
        };

    public static TheoryData<string> EnvelopeFixtures()
    {
        var data = new TheoryData<string>();
        foreach (var name in EnvelopeFixtureNames())
        {
            data.Add(name);
        }

        return data;
    }

    public static TheoryData<string> WebhookFixtures() =>
        new() { "receive.body.json", "status.body.json", "messenger_status.body.json" };

    [Fact]
    public void EveryEnvelopeFixtureHasACall()
    {
        var unmapped = EnvelopeFixtureNames().Where(name => !Calls.ContainsKey(name)).ToList();

        Assert.Empty(unmapped);
    }

    [Theory]
    [MemberData(nameof(EnvelopeFixtures))]
    public async Task MutatedEnvelopesNeverEscapeAsRawExceptions(string fixture)
    {
        var call = Calls[fixture];
        var failures = new List<string>();

        foreach (var variant in Variants("envelopes/" + fixture, Fixtures.Bytes("envelopes/" + fixture)))
        {
            var (client, _) = TestClient.RespondingWith(System.Text.Encoding.UTF8.GetString(variant.Body));
            var exception = await Record.ExceptionAsync(() => call(client));
            Judge(variant, exception, exception is null or AdsefidTransportException, failures);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [MemberData(nameof(WebhookFixtures))]
    public void MutatedWebhookBodiesNeverEscapeAsRawExceptions(string fixture)
    {
        var vector = Fixtures.Json("webhooks/signature_vector.json");
        var secret = vector.GetProperty("secret").GetString()!;
        var failures = new List<string>();

        foreach (var variant in Variants("webhooks/" + fixture, Fixtures.Bytes("webhooks/" + fixture)))
        {
            var timestamp = WebhookSigner.Now();
            var signature = WebhookSigner.Sign(secret, timestamp, variant.Body);
            var exception = Record.Exception(() => WebhookVerifier.VerifyAndParse(variant.Body, signature, timestamp, secret));
            Judge(variant, exception, exception is null or AdsefidWebhookVerificationException, failures);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static IEnumerable<string> EnvelopeFixtureNames() =>
        Directory.GetFiles(Path.Combine(Fixtures.Directory, "envelopes"), "*.json")
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!;

    private static void Judge(Variant variant, Exception? exception, bool domainOutcome, List<string> failures)
    {
        var outcome = exception is null ? "succeeded" : exception.GetType().Name + ": " + exception.Message;
        if (!domainOutcome)
        {
            failures.Add($"{variant.Name} -> raw {outcome}");
        }
        else if (variant.Expectation == Expect.Raise && exception is null)
        {
            failures.Add($"{variant.Name} -> expected an SDK exception, but it succeeded");
        }
        else if (variant.Expectation == Expect.Succeed && exception is not null)
        {
            failures.Add($"{variant.Name} -> expected success, got {outcome}");
        }
    }

    private static IEnumerable<Variant> Variants(string fixture, byte[] original)
    {
        yield return new Variant("truncated", original[..(original.Length / 2)], Expect.Raise);

        var positions = new List<List<object>>();
        Walk(JsonNode.Parse(original)!, [], positions);

        foreach (var segments in positions)
        {
            var path = PathOf(segments);
            var inArray = segments[^1] is int;
            var rule = inArray ? ElementRule(JsonNode.Parse(original)!, segments) : Classify(fixture, path);
            var kind = Resolve(JsonNode.Parse(original)!, segments)?.GetValueKind();

            if (!inArray)
            {
                yield return Make($"delete {path}", original, segments, null, remove: true, rule switch
                {
                    Rule.Required or Rule.NullableKeyRequired => Expect.Raise,
                    Rule.Nullable or Rule.AbsentOk => Expect.Succeed,
                    _ => Expect.Any,
                });
            }

            yield return Make($"null {path}", original, segments, null, remove: false, rule switch
            {
                Rule.Required => Expect.Raise,
                Rule.Nullable or Rule.NullableKeyRequired => Expect.Succeed,
                _ => Expect.Any,
            });

            var replacements = new (string Label, Func<JsonNode> Make, JsonValueKind Kind)[]
            {
                ("string", () => JsonValue.Create("x")!, JsonValueKind.String),
                ("number", () => JsonValue.Create(12345)!, JsonValueKind.Number),
                ("bool", () => JsonValue.Create(true)!, JsonValueKind.True),
                ("[]", () => new JsonArray(), JsonValueKind.Array),
                ("{}", () => new JsonObject(), JsonValueKind.Object),
            };

            foreach (var (label, create, replacementKind) in replacements)
            {
                var same = kind is { } k && (k == replacementKind || (k == JsonValueKind.False && replacementKind == JsonValueKind.True));
                var strict = rule == Rule.Required && !inArray && kind is not (null or JsonValueKind.Null) && !same;
                yield return Make($"{label} at {path}", original, segments, create(), remove: false, strict ? Expect.Raise : Expect.Any);
            }

            if (kind == JsonValueKind.String
                && rule != Rule.FreeForm
                && Resolve(JsonNode.Parse(original)!, segments)!.GetValue<string>() is { } text
                && text.Contains('T', StringComparison.Ordinal)
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                yield return Make($"junk datetime at {path}", original, segments, JsonValue.Create("not-a-date")!, remove: false, Expect.Raise);
            }
        }
    }

    private static Variant Make(string name, byte[] original, List<object> segments, JsonNode? replacement, bool remove, Expect expectation)
    {
        var root = JsonNode.Parse(original)!;
        var parent = Resolve(root, segments[..^1])!;
        switch (parent, segments[^1])
        {
            case (JsonObject obj, string key) when remove:
                obj.Remove(key);
                break;
            case (JsonObject obj, string key):
                obj[key] = replacement;
                break;
            case (JsonArray array, int index):
                array[index] = replacement;
                break;
        }

        return new Variant(name, System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()), expectation);
    }

    private static void Walk(JsonNode node, List<object> segments, List<List<object>> positions)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj)
                {
                    var next = new List<object>(segments) { key };
                    positions.Add(next);
                    if (child is not null)
                    {
                        Walk(child, next, positions);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var next = new List<object>(segments) { i };
                    positions.Add(next);
                    if (array[i] is { } child)
                    {
                        Walk(child, next, positions);
                    }
                }

                break;
        }
    }

    private static JsonNode? Resolve(JsonNode root, IEnumerable<object> segments)
    {
        var current = root;
        foreach (var segment in segments)
        {
            current = segment switch
            {
                string key => current![key],
                int index => current![index],
                _ => throw new InvalidOperationException(),
            };
        }

        return current;
    }

    private static string PathOf(List<object> segments) =>
        string.Concat(segments.Select((segment, i) => segment is int ? "[]" : (i == 0 ? "" : ".") + segment));

    private static Rule ElementRule(JsonNode root, List<object> segments)
    {
        var parentPath = PathOf(segments[..^1]);
        var isDictionaryChild = DictionaryPaths.Any(p => parentPath == p || parentPath.StartsWith(p + ".", StringComparison.Ordinal));
        return !isDictionaryChild && Resolve(root, segments)?.GetValueKind() == JsonValueKind.Object
            ? Rule.Required
            : Rule.FreeForm;
    }

    private static Rule Classify(string fixture, string path)
    {
        if (DictionaryPaths.Any(p => path.StartsWith(p + ".", StringComparison.Ordinal)))
        {
            return Rule.FreeForm;
        }

        var key = path[(path.LastIndexOf('.') + 1)..];
        if (NullableKeys.Contains(key))
        {
            return Rule.Nullable;
        }

        if (AbsentOkKeys.Contains(key) && path != "data[].line_selector")
        {
            return Rule.AbsentOk;
        }

        if (key == "message_id")
        {
            if (fixture.Contains("send_", StringComparison.Ordinal)
                && (path.Contains("receptors[]", StringComparison.Ordinal) || path.Contains("messages[]", StringComparison.Ordinal)))
            {
                return Rule.Nullable;
            }

            if (fixture.Contains("cancel", StringComparison.Ordinal)
                && (path.Contains("cancelled_messages[]", StringComparison.Ordinal) || path.Contains("failed_to_cancel[]", StringComparison.Ordinal)))
            {
                return Rule.NullableKeyRequired;
            }
        }

        return Rule.Required;
    }

    private static Task SendBulkMessenger(AdsefidClient client) => client.Messenger.SendBulkAsync(
        new SendBulkMessengerRequest { Receptors = [new BulkMessengerReceptor { Receptor = "r" }], Message = "m", Profile = Profile });

    private static Task SendP2PMessenger(AdsefidClient client) => client.Messenger.SendP2PAsync(
        new SendP2PMessengerRequest { Receptors = [new P2PMessengerReceptor { Receptor = "r", Message = "m" }], Profile = Profile });

    private static Task SendTemplateSms(AdsefidClient client) => client.Sms.SendTemplateAsync(
        new SendTemplateSmsRequest
        {
            TemplateId = "t",
            Parameters = new Dictionary<string, TemplateParameterValue>(),
            Receptor = "r",
            LineNumber = "3000",
        });
}
