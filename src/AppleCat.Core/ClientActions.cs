namespace AppleCat.Core;

/// <summary>Something that a program's own interface can do, such as an item of its menus. It is a command too.</summary>
/// <param name="Name">What to type after a slash.</param>
/// <param name="About">What it does, in a few words.</param>
/// <param name="Keys">The keys for it now, or empty.</param>
/// <param name="Run">Does it, and returns false when it can't be done just now.</param>
public sealed record ClientAction(string Name, string About, string Keys, Func<bool> Run);

/// <summary>What the interface adds to the commands. A window has much of it, and a terminal little.</summary>
public interface IClientActions
{
    IReadOnlyList<ClientAction> Actions { get; }

    /// <summary>What is in the message box now.</summary>
    string Input { get; set; }

    /// <summary>
    /// Gives an action other keys: none when empty, and its usual ones for null. Returns what is
    /// wrong with them, or null.
    /// </summary>
    string? Bind(string action, string? keys);
}
