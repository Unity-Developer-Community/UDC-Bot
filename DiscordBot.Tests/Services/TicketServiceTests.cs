using Discord;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class TicketServiceTests
{
    private const ulong Everyone = 1, Member = 2, Moderators = 3, Bot = 4, OtherRole = 5;

    private static List<Overwrite> Overwrites(params Overwrite[] category) =>
        TicketService.ComplaintOverwrites(category, Everyone, Member, Moderators, Bot);

    [Fact]
    public void ComplaintOverwrites_OnlyMemberModeratorsAndBotSeeTheChannel()
    {
        var overwrites = Overwrites();

        Assert.Equal(
            [
                (Everyone, PermissionTarget.Role, PermValue.Deny),
                (Member, PermissionTarget.User, PermValue.Allow),
                (Moderators, PermissionTarget.Role, PermValue.Allow),
                (Bot, PermissionTarget.User, PermValue.Allow),
            ],
            overwrites.Select(x => (x.TargetId, x.TargetType, x.Permissions.ViewChannel)));
    }

    [Fact]
    public void ComplaintOverwrites_KeepsTheCategorysOtherOverwrites_AndReplacesItsOwnTargets()
    {
        var overwrites = Overwrites(
            new Overwrite(Everyone, PermissionTarget.Role, new OverwritePermissions(viewChannel: PermValue.Allow)),
            new Overwrite(OtherRole, PermissionTarget.Role, new OverwritePermissions(sendMessages: PermValue.Deny)));

        Assert.Equal(5, overwrites.Count);
        Assert.Equal(PermValue.Deny, Assert.Single(overwrites, x => x.TargetId == Everyone).Permissions.ViewChannel);
        Assert.Equal(PermValue.Deny, Assert.Single(overwrites, x => x.TargetId == OtherRole).Permissions.SendMessages);
    }
}
