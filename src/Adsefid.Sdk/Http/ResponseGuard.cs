using Adsefid.Sdk.Messenger.Models;
using Adsefid.Sdk.Sms.Models;
using Adsefid.Sdk.User.Models;
using Adsefid.Sdk.Webhooks;

namespace Adsefid.Sdk.Http;

internal static class ResponseGuard
{
    public static string? FindMissing(object data) => data switch
    {
        SendSingleSmsResponse m => Text(m.LineNumber, nameof(m.LineNumber)) ?? Text(m.Receptor, nameof(m.Receptor)),
        SendBulkSmsResponse m => Items(m.Receptors, nameof(m.Receptors), item => Text(item.Receptor, nameof(item.Receptor)))
            ?? Text(m.Message, nameof(m.Message))
            ?? Text(m.LineNumber, nameof(m.LineNumber))
            ?? Present(m.Counts, nameof(m.Counts)),
        SendP2PSmsResponse m => Items(m.Messages, nameof(m.Messages), item =>
                Text(item.Receptor, nameof(item.Receptor)) ?? Text(item.Message, nameof(item.Message)))
            ?? Text(m.LineNumber, nameof(m.LineNumber))
            ?? Present(m.Counts, nameof(m.Counts)),
        SendTemplateSmsResponse m => Text(m.LineNumber, nameof(m.LineNumber))
            ?? Text(m.TemplateId, nameof(m.TemplateId))
            ?? Text(m.Receptor, nameof(m.Receptor))
            ?? Text(m.Message, nameof(m.Message))
            ?? Present(m.Parameters, nameof(m.Parameters)),
        GetSmsStatusResponse m => Items(m.Receptors, nameof(m.Receptors), item => Text(item.Receptor, nameof(item.Receptor))),
        CancelSmsResponse m => Items(m.CancelledMessages, nameof(m.CancelledMessages), _ => null)
            ?? Items(m.FailedToCancel, nameof(m.FailedToCancel), _ => null),
        GetReceivedSmsResponse m => Items(m.Messages, nameof(m.Messages), item =>
            Text(item.Message, nameof(item.Message))
            ?? Text(item.LineNumber, nameof(item.LineNumber))
            ?? Text(item.Sender, nameof(item.Sender))),
        SendSingleMessengerResponse m => Text(m.Receptor, nameof(m.Receptor)) ?? Text(m.Messenger, nameof(m.Messenger)),
        SendBulkMessengerResponse m => Items(m.Receptors, nameof(m.Receptors), item => Text(item.Receptor, nameof(item.Receptor)))
            ?? Text(m.Message, nameof(m.Message))
            ?? Present(m.Counts, nameof(m.Counts))
            ?? Text(m.Messenger, nameof(m.Messenger)),
        SendP2PMessengerResponse m => Items(m.Receptors, nameof(m.Receptors), item =>
                Text(item.Receptor, nameof(item.Receptor)) ?? Text(item.Message, nameof(item.Message)))
            ?? Present(m.Counts, nameof(m.Counts))
            ?? Text(m.Messenger, nameof(m.Messenger)),
        SendTemplateMessengerResponse m => Text(m.TemplateId, nameof(m.TemplateId))
            ?? Text(m.Receptor, nameof(m.Receptor))
            ?? Text(m.Message, nameof(m.Message))
            ?? Text(m.Messenger, nameof(m.Messenger))
            ?? Present(m.Parameters, nameof(m.Parameters)),
        GetMessengerStatusResponse m => Items(m.Receptors, nameof(m.Receptors), item => Text(item.Receptor, nameof(item.Receptor))),
        CancelMessengerResponse m => Items(m.CancelledMessages, nameof(m.CancelledMessages), _ => null)
            ?? Items(m.FailedToCancel, nameof(m.FailedToCancel), _ => null),
        UserInfo m => Text(m.Name, nameof(m.Name)) ?? Text(m.AccountStatus, nameof(m.AccountStatus)),
        List<UserLine> m => Items(m, "data", item => Text(item.LineNumber, nameof(item.LineNumber)) ?? Text(item.LineName, nameof(item.LineName))),
        List<UserProfile> m => Items(m, "data", item => Text(item.Name, nameof(item.Name)) ?? Text(item.Messenger, nameof(item.Messenger))),
        GetUserTemplatesResponse m => Items(m.Items, nameof(m.Items), item =>
            Text(item.TemplateId, nameof(item.TemplateId))
            ?? Text(item.Content, nameof(item.Content))
            ?? Present(item.Parameters, nameof(item.Parameters))),
        List<ReceivedMessageItem> m => Items(m, "data", item =>
            Text(item.LineNumber, nameof(item.LineNumber))
            ?? Text(item.Sender, nameof(item.Sender))
            ?? Text(item.Message, nameof(item.Message))),
        List<StatusUpdateItem> m => Items(m, "data", _ => null),
        _ => null,
    };

    private static string? Text(string? value, string name) => value is null ? name : null;

    private static string? Present(object? value, string name) => value is null ? name : null;

    private static string? Items<T>(IReadOnlyList<T>? items, string name, Func<T, string?> check)
    {
        if (items is null)
        {
            return name;
        }

        foreach (var item in items)
        {
            if (item is null)
            {
                return name;
            }

            if (check(item) is { } missing)
            {
                return missing;
            }
        }

        return null;
    }
}
