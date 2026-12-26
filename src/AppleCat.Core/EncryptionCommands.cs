namespace AppleCat.Core;

/// <summary>The commands for encrypted conversations.</summary>
public static partial class Commands
{
    private static IEnumerable<Command> EncryptionCommands() =>
    [
        new("setkey", "[CHANNEL OR NICK] KEY", "Encrypts a conversation with FiSH. Everyone in it needs the same key", c =>
        {
            var (first, rest) = CommandCall.Split(c.Rest);
            var (where, key) = rest.Length > 0 ? (first, rest) : (c.Conversation.IsTalk ? c.Conversation.Name : "", first);
            return where.Length == 0 || key.Length == 0 || ChatNetwork.IsService(where) ? Usage(c, "setkey") : Task.FromResult(SetKey(c.Network, where, key));
        }, "key"),
        new("delkey", "[CHANNEL OR NICK]", "Stops encrypting a conversation, and forgets its key", c =>
        {
            var where = c.Rest.Length > 0 ? c.Rest : c.Conversation.IsTalk ? c.Conversation.Name : "";
            if (where.Length > 0 && !c.Network.Fish.Has(where))
            {
                c.App.Announcer.Answer($"{where} isn't encrypted");
                return Task.FromResult(false);
            }

            return where.Length == 0 ? Usage(c, "delkey") : Task.FromResult(SetKey(c.Network, where, null));
        }),
        new("keys", "", "Lists the encrypted conversations, without their keys", c =>
        {
            var names = c.Network.Fish.Names.Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            c.App.Announcer.Answer(names.Count == 0 ? "Nothing is encrypted here" : "Encrypted: " + Wording.And(names));
            return Yes;
        }),
    ];

    /// <summary>Encrypts a conversation, or stops that when the key is null, and says so.</summary>
    public static bool SetKey(ChatNetwork network, string where, string? key)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(where);
        if (network.Fish.Set(where, key) is { } trouble)
        {
            network.App.Announcer.Answer(trouble);
            return false;
        }

        network.App.Announcer.Answer(key is null ? $"What you say to {where} isn't encrypted any more"
            : $"What you say to {where} is encrypted from now on" + (key.Length < Fish.ShortestGoodKey ? $". A key of {Fish.ShortestGoodKey} characters or more is harder to guess" : ""));
        network.App.Sound(key is null ? SoundEvent.Unencrypted : SoundEvent.Encrypted, network.Find(where) ?? network.Server);
        return true;
    }
}
