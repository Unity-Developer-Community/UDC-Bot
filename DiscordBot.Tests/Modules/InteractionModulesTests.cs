using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Discord;
using Discord.Interactions;
using Discord.Rest;
using Microsoft.Extensions.DependencyInjection;

namespace DiscordBot.Tests.Modules;

/// <summary>Builds every interaction module the way the bot does at startup, without Discord.</summary>
public class InteractionModulesTests
{
    [Fact]
    public async Task AllModulesRegister_WithinDiscordsLimits()
    {
        using var client = new DiscordRestClient();
        using var service = new InteractionService(client);

        await service.AddModulesAsync(typeof(DiscordBot.Program).Assembly, new StubServices());

        var slash = service.SlashCommands.Select(c => (Path: Path(c.Module, c.Name), Command: c)).ToList();
        Assert.Empty(slash.GroupBy(c => c.Path).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(slash, c =>
        {
            Assert.All(c.Path.Split(' '), name => Assert.Matches(new Regex("^[-_a-z0-9]{1,32}$"), name));
            Assert.InRange(c.Command.Description.Length, 1, 100);
            Assert.InRange(c.Command.Parameters.Count, 0, 25);
            Assert.All(c.Command.Parameters, p => Assert.InRange(p.Description.Length, 1, 100));
            // Discord refuses a required option after an optional one.
            Assert.Equal(c.Command.Parameters.OrderByDescending(p => p.IsRequired).Select(p => p.Name),
                c.Command.Parameters.Select(p => p.Name));
        });

        // A group counts once, and can't share its name with a plain command.
        var topLevel = slash.Select(c => c.Path.Split(' ')[0]).Distinct().ToList();
        Assert.InRange(topLevel.Count, 1, 100);
        Assert.DoesNotContain(topLevel, name => slash.Any(c => c.Path == name) && slash.Any(c => c.Path.StartsWith(name + " ")));

        foreach (var type in new[] { ApplicationCommandType.User, ApplicationCommandType.Message })
        {
            var names = service.ContextCommands.Where(c => c.CommandType == type).Select(c => c.Name).ToList();
            Assert.Equal(names.Distinct(), names);
            Assert.InRange(names.Count, 0, 15);
        }

        // /help lists what any member can use.
        var help = string.Join('\n', DiscordBot.Services.SlashHelp.Pages(service.SlashCommands));
        Assert.Contains("`/remind add` : ", help);
        Assert.Contains("`/quote` : ", help);
        Assert.DoesNotContain("`/admin ", help);
        Assert.Empty(DiscordBot.Services.SlashHelp.Pages(service.SlashCommands, "no such command"));
    }

    /// <summary>The command as members type it, without the slash.</summary>
    private static string Path(ModuleInfo module, string name)
    {
        for (var current = module; current != null; current = current.Parent)
            if (current.IsSlashGroup)
                name = $"{current.SlashGroupName} {name}";
        return name;
    }

    /// <summary>Stands in for every service a module asks for; none of them is used while registering.</summary>
    private sealed class StubServices : IServiceProvider, IServiceScopeFactory, IServiceScope
    {
        // Discord.Net opens a scope while it builds each module.
        public IServiceScope CreateScope() => this;
        public IServiceProvider ServiceProvider => this;
        public void Dispose() { }

        public object GetService(Type type) => type == typeof(IServiceScopeFactory) ? this : type.IsInterface
            ? typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, Type.EmptyTypes)!
                .MakeGenericMethod(type, typeof(Unused)).Invoke(null, null)!
            : RuntimeHelpers.GetUninitializedObject(type);
    }

    public class Unused : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new NotSupportedException(method?.Name);
    }
}
