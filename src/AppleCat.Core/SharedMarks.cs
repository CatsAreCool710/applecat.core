using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Keeps muted and pinned conversations the same here and in the other clients of a soju user.
/// soju first tells everything that is on, and then says that it did. What isn't among it is off.
/// </summary>
internal sealed class SharedMarks(ChatNetwork network)
{
    private const string Muted = "soju.im/muted";
    private const string Pinned = "soju.im/pinned";

    /// <summary>What soju told so far, until it is done. Null after that.</summary>
    private HashSet<(string Name, string Key)>? _told = [];

    public static readonly string[] Keys = [Muted, Pinned];

    /// <summary>A new connection: soju tells everything again.</summary>
    public void Reset() => _told = [];

    public void Handle(MetadataEvent e)
    {
        if (!IsShared(e.Target) || !Keys.Contains(e.Key))
        {
            return;
        }

        var name = network.Key(e.Target);
        if (_told is null)
        {
            // Changed just now, somewhere else or here.
            Take(network.ConfigOf(e.Target), e.Key, e.Value == "1");
        }
        else if (e.Value == "1")
        {
            _told.Add((name, e.Key));
            network.ConfigOf(e.Target);
        }
        else
        {
            _told.Remove((name, e.Key));
        }
    }

    public void Handle(MetadataFollowedEvent e)
    {
        if (_told is not { } told || !e.Keys.Intersect(Keys).Any())
        {
            return;
        }

        _told = null;
        foreach (var config in network.Config.Conversations.Where(c => IsShared(c.Name)).ToList())
        {
            foreach (var key in e.Keys.Intersect(Keys))
            {
                var there = told.Contains((network.Key(config.Name), key));
                if (there != Agreed(config, key))
                {
                    // It changed there while we were away, and that is newer than what we know.
                    Take(config, key, there);
                }
                else if (IsOn(config, key) != there)
                {
                    Tell(config, key);
                }
            }
        }
    }

    /// <summary>Something was changed here.</summary>
    public void Changed(ConversationConfig config)
    {
        if (_told is not null || !network.IsConnected || !IsShared(config.Name))
        {
            return;
        }

        foreach (var key in Keys.Where(k => IsOn(config, k) != Agreed(config, k)))
        {
            Tell(config, key);
        }
    }

    /// <summary>Those of the bouncer itself are nobody's channels or chats.</summary>
    private static bool IsShared(string name) => name.Length > 0 && name[0] != '*';

    private static bool IsOn(ConversationConfig config, string key) => key == Muted ? config.Notices == NoticeLevel.Nothing : config.IsPinned;

    private static bool Agreed(ConversationConfig config, string key) => key == Muted ? config.WasSharedMuted : config.WasSharedPinned;

    private static void Agree(ConversationConfig config, string key, bool isOn)
    {
        if (key == Muted)
        {
            config.WasSharedMuted = isOn;
        }
        else
        {
            config.WasSharedPinned = isOn;
        }
    }

    private void Take(ConversationConfig config, string key, bool isOn)
    {
        // First, so that taking it isn't taken for a change of the user's.
        Agree(config, key, isOn);
        if (IsOn(config, key) != isOn)
        {
            if (key == Muted)
            {
                network.SetNotices(config, isOn ? NoticeLevel.Nothing : NoticeLevel.Usual);
            }
            else
            {
                network.SetPinned(config, isOn);
            }
        }

        network.App.SaveSoon();
    }

    private void Tell(ConversationConfig config, string key)
    {
        var isOn = IsOn(config, key);
        Agree(config, key, isOn);
        network.App.SaveSoon();
        _ = network.SendAsync(irc => irc.SetMetadataAsync(config.Name, key, isOn ? "1" : "0"));
    }
}
