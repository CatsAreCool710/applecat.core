using AppleCat.Irc.Session;
using AppleCat.Core.Extensions;

namespace AppleCat.TestPlugin;

public sealed class TestPlugin : IPlugin
{
    public void Start(Extension applecat)
    {
        ArgumentNullException.ThrowIfNull(applecat);
        applecat.OnEvent<MessageEvent>((_, message) => message with { Text = message.Text + ", says a plugin" });
        applecat.AddCommand("plugged", "", "Says that it is there", call =>
        {
            call.App.Announcer.Answer("plugged in");
            return Task.FromResult(true);
        });
    }
}
