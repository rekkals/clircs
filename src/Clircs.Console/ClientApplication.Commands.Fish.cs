using System.Security.Cryptography;
using Clircs.Commands;
using Clircs.Infrastructure;
using Clircs.Sessions;
using Clircs.State;

namespace Clircs.ConsoleClient;

internal sealed partial class ClientApplication
{
    private const string FishSetUsage = "/fish set [target] [--cbc|--ecb]";
    private const string FishStatusUsage = "/fish status [target]";
    private const string FishClearUsage = "/fish clear [target]";

    private void RegisterFishCommand()
    {
        _commands.Register(new CommandDefinition(
            "fish",
            [],
            "/fish <command> [arguments]",
            "Manage FiSH keys for channels and queries.",
            (context, input, _) => ValueTask.FromResult(ConfigureFish(context, input)),
            extendedHelp:
            [
                new("Set key", FishSetUsage),
                new("Show key status", FishStatusUsage),
                new("Clear key", FishClearUsage)
            ],
            topicHelp: FishHelp)
        {
            HasSubcommandHelpIndex = true
        });
    }

    private static PresentationBlock? FishHelp(string requested)
    {
        var topic = requested.TrimStart('/').ToLowerInvariant();
        var detail = topic switch
        {
            "set" => (FishSetUsage, "Enter a FiSH key at the masked prompt"),
            "status" => (FishStatusUsage, "Show whether a FiSH key is saved and which mode it uses"),
            "clear" => (FishClearUsage, "Remove a saved FiSH key"),
            _ => default
        };
        if (detail == default) return null;

        var fields = new List<PresentationField>
        {
            new("Usage", detail.Item1),
            new("Description", detail.Item2)
        };

        if (topic == "set")
        {
            fields.Add(new("Mode", "New keys default to CBC. Replacing a key keeps its mode unless you specify one."));
        }

        return new PresentationBlock("HELP:", fields, TitleHighlight: $"/fish {topic}");
    }

    private CommandResult ConfigureFish(CommandContext context, CommandInput input)
    {
        var operation = input.Arguments.FirstOrDefault()?.ToLowerInvariant();
        var usage = operation switch
        {
            "set" => FishSetUsage,
            "status" => FishStatusUsage,
            "clear" => FishClearUsage,
            _ => null
        };
        if (usage is null)
        {
            return CommandResult.Failure("Usage: /fish <set|status|clear> [arguments]");
        }

        var argumentCount = input.Arguments.Count;
        FishMode? mode = null;
        if (operation == "set" && argumentCount > 1)
        {
            mode = input.Arguments[^1].ToLowerInvariant() switch
            {
                "--cbc" => FishMode.Cbc,
                "--ecb" => FishMode.Ecb,
                _ => null
            };

            if (mode is not null) argumentCount--;
        }

        if (argumentCount > 2 ||
            (argumentCount == 2 && input.Arguments[1].StartsWith("--", StringComparison.Ordinal)))
        {
            return CommandResult.Failure($"Usage: {usage}");
        }

        var (session, buffer) = ResolveWindowContext(context);
        if (session is null || ProfileFor(session) is not { } profile)
        {
            return CommandResult.Failure("FiSH requires a saved network profile. Connect with /server <profile>.");
        }

        var target = argumentCount == 2 ? input.Arguments[1] : null;
        if (target is null && buffer is { Kind: BufferKind.Channel or BufferKind.Query })
        {
            target = buffer.Name;
        }

        if (string.IsNullOrEmpty(target))
        {
            return CommandResult.Failure("Specify a channel or nickname, or use /fish in a channel or query.");
        }

        if (target == session.State.StatusBuffer.Name ||
            target.StartsWith(':') || target.Contains(',') ||
            target.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            return CommandResult.Failure("Specify one channel or nickname.");
        }

        target = session.Features.NormalizeMessageTarget(target);
        if (_fishKeys.LoadError is { } loadError)
        {
            return CommandResult.Failure(loadError);
        }

        var caseMapping = session.State.CaseMapping;
        try
        {
            switch (operation)
            {
                case "set":
                    var secret = _presenter.ReadSecret("FiSH key (Esc cancels): ");
                    if (secret is null)
                    {
                        return CommandResult.Failure("FiSH key entry canceled.");
                    }

                    var savedMode = _fishKeys.Set(profile.Id, target, caseMapping, secret, mode);
                    return CommandResult.Success($"Saved FiSH key for {target} ({savedMode.ToString().ToUpperInvariant()}).");

                case "clear":
                    return CommandResult.Success(_fishKeys.Remove(profile.Id, target, caseMapping)
                        ? $"Cleared FiSH key for {target}."
                        : $"No FiSH key saved for {target}.");

                default:
                    var key = _fishKeys.Get(profile.Id, target, caseMapping);
                    if (key is null)
                    {
                        return CommandResult.Success($"No FiSH key saved for {target}.");
                    }

                    CryptographicOperations.ZeroMemory(key.Key);
                    return CommandResult.Success($"FiSH key saved for {target} ({key.Mode.ToString().ToUpperInvariant()}).");
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or
            InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }
}
