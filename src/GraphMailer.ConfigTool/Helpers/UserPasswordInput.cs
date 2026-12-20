using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// The password boxes of the user dialog. A saved password is a hash and cannot be shown, so
/// editing a user starts with empty boxes: left empty they keep the saved password, filled in
/// they replace it.
/// </summary>
internal static class UserPasswordInput
{
    internal const int MinLength = 8;

    /// <summary>Whether <paramref name="value"/> is a password as saved, as opposed to one just typed.</summary>
    internal static bool IsStored(string? value) => PasswordHash.IsHash(value);

    /// <summary>The message to show, or null when the input is fine.</summary>
    internal static string? Validate(string password, string confirm, bool hasStored)
    {
        if (password.Length == 0 && confirm.Length == 0 && hasStored)
            return null;
        if (password.Length == 0)
            return "Password is required.";
        if (password.Length < MinLength)
            return $"The password needs at least {MinLength} characters.";
        if (password != confirm)
            return "Passwords do not match.";
        return null;
    }

    /// <summary>What the dialog hands back: the new password, or the saved one when none was typed.</summary>
    internal static string Result(string password, string? stored)
        => password.Length == 0 && stored is not null ? stored : password;
}
