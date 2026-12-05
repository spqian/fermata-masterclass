using Fermata.Agent.Prompts;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class AgentToolRegistry(IEnumerable<IAgentTool> tools)
{
    private readonly IReadOnlyDictionary<string, IAgentTool> byName = tools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);

    public IReadOnlyList<GeminiToolDeclaration> DeclarationsFor(InstrumentProfile profile) =>
        byName.Values.Where(tool => tool.IsEnabledFor(profile)).Select(tool => tool.Declaration).ToArray();

    public IReadOnlyList<GeminiToolDeclaration> DeclarationsFor(AgentToolContext context) =>
        byName.Values.Where(tool => Enabled(tool, context)).Select(tool => tool.Declaration).ToArray();

    public Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, GeminiFunctionCall call, CancellationToken ct) =>
        byName.TryGetValue(call.Name, out var tool) && Enabled(tool, context)
            ? tool.ExecuteAsync(context, call.Args, ct)
            : Task.FromResult(ToolData.Error("This tool is unavailable for the current lesson."));

    private static bool Enabled(IAgentTool tool, AgentToolContext context) =>
        tool.IsEnabledFor(context.Profile) && tool.IsAvailable(context);
}
