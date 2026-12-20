using FluentAssertions;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The password boxes of the user dialog now that a saved password is a hash: it cannot be
/// shown, empty boxes keep it, a typed password replaces it.
/// </summary>
public sealed class UserPasswordInputTests
{
    private static readonly string Stored = PasswordHash.Create("saved-one", 1000);

    [Fact]
    public void IsStored_Hash_IsTrue_TypedPassword_IsFalse()
    {
        UserPasswordInput.IsStored(Stored).Should().BeTrue();
        UserPasswordInput.IsStored("just typed").Should().BeFalse();
        UserPasswordInput.IsStored("").Should().BeFalse();
        UserPasswordInput.IsStored(null).Should().BeFalse();
    }

    [Fact]
    public void Validate_EmptyBoxes_AreFineOnlyWhenAPasswordIsSaved()
    {
        UserPasswordInput.Validate("", "", hasStored: true).Should().BeNull();
        UserPasswordInput.Validate("", "", hasStored: false).Should().Be("Password is required.");
    }

    [Theory]
    [InlineData("short", "short", "The password needs at least 8 characters.")]
    [InlineData("long-enough", "different!", "Passwords do not match.")]
    [InlineData("", "only-confirm", "Password is required.")]
    public void Validate_ATypedPassword_IsCheckedAsBefore_EvenWhenOneIsSaved(string password, string confirm, string expected)
    {
        UserPasswordInput.Validate(password, confirm, hasStored: true).Should().Be(expected);
        UserPasswordInput.Validate(password, confirm, hasStored: false).Should().Be(expected);
    }

    [Fact]
    public void Validate_GoodPassword_IsFine()
        => UserPasswordInput.Validate("long-enough", "long-enough", hasStored: false).Should().BeNull();

    [Fact]
    public void Result_NothingTyped_KeepsTheSavedPassword()
        => UserPasswordInput.Result("", Stored).Should().Be(Stored);

    [Fact]
    public void Result_SomethingTyped_ReplacesIt()
        => UserPasswordInput.Result("brand-new-pw", Stored).Should().Be("brand-new-pw");

    [Fact]
    public void Result_NothingSaved_HandsBackWhatWasTyped()
        => UserPasswordInput.Result("brand-new-pw", null).Should().Be("brand-new-pw");
}
