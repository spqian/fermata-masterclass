using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public interface IAgentTool
{
    string Name { get; }
    GeminiToolDeclaration Declaration { get; }
    bool IsEnabledFor(InstrumentProfile profile);
    bool IsAvailable(AgentToolContext context) => context.Grounded;
    Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct);
}
