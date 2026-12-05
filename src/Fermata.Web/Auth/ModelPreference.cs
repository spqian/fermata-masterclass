using Fermata.Agent.Gemini;
using Fermata.Core.Stores;
using Microsoft.Extensions.Options;

namespace Fermata.Web.Auth;

internal sealed class ModelPreference(UserProfileStore profiles)
{
    public string? Model { get; private set; }

    public async Task LoadAsync(string id, CancellationToken ct) =>
        Model = (await profiles.LoadAsync(id, ct))?.PreferredModel;
}

internal sealed class UserGeminiOptions(IOptionsFactory<GeminiOptions> factory, ModelPreference preference) : IOptions<GeminiOptions>
{
    public GeminiOptions Value
    {
        get
        {
            var value = factory.Create(Options.DefaultName);
            if (preference.Model is { } model)
                value.TeacherModel = value.DrillModel = model;
            return value;
        }
    }
}
