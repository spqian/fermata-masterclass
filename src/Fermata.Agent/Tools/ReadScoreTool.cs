using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class ReadScoreTool(IScoreCropper cropper) : IAgentTool
{
    public string Name => "read_score";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("read_score",
        "Read the authoritative score PNG for a measure or for a page and system_index. Verify notation visually.",
        """{"type":"object","properties":{"measure":{"type":"integer"},"page":{"type":"integer"},"system_index":{"type":"integer"}}}""");

    public bool IsEnabledFor(InstrumentProfile profile) => true;
    public bool IsAvailable(AgentToolContext context) => context.Grounded &&
        context.Masterclass is not null && context.ScorePrep is not null;

    public async Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        var measure = ToolData.Int(args, "measure");
        var page = ToolData.Int(args, "page");
        var systemIndex = ToolData.Int(args, "system_index");
        if (measure is < 0 || measure is null && (page is null or < 0 || systemIndex is null or < 0))
            return ToolData.Error("Supply a measure or both page and system_index.");
        if (!IsAvailable(context))
            return ToolData.Error("No prepared score image is available.");
        byte[] png;
        try { png = await cropper.CropMeasureOrSystemAsync(context.Masterclass!, context.ScorePrep!, measure, page, systemIndex, ct); }
        catch (KeyNotFoundException) { return ToolData.Error("The requested measure or system is not in the prepared score."); }
        return png.Length == 0 ? ToolData.Error("The requested score crop is unreadable.") :
        [
            ToolData.Json(new { measure, page, systemIndex, source = "uploaded_score_image" }),
            new() { InlineData = new("image/png", png) }
        ];
    }
}
