using AiCoding.Engine;
using AiCoding.Online;

namespace AiCoding.Agents;

/// <summary>
/// Who thinks with which model. Everybody uses the model of the settings, unless a role has an online one of its own.
/// So an online model can lead the work while the graphics card does it, or the other way around.
/// </summary>
/// <param name="engine">The model on the graphics card. Null when the main model is an online one.</param>
/// <param name="online">The online models in use, by their name in the settings.</param>
sealed class Seats(Options options, ModelEngine? engine, OnlineClient? client, IReadOnlyDictionary<string, OnlineModel> online)
{
    public const string Same = "same";

    public ModelEngine? Engine => engine;
    public IReadOnlyCollection<OnlineModel> Online => [.. online.Values];

    /// <summary>The name of the model of a role: that of a file, or an online one.</summary>
    /// <param name="role">coordinator, coder and so on. Empty for the main model, which also writes the notes and answers /btw.</param>
    public static string ModelOf(Options options, string role) => options.ModelPerRole.GetValueOrDefault(role, Same) is { } own && Catalog.IsOnline(own) ? own : options.Model;

    /// <summary>All online models that the settings ask for.</summary>
    public static List<string> OnlineIn(Options options) => [.. options.ModelPerRole.Keys.Append("").Select(r => ModelOf(options, r)).Where(Catalog.IsOnline).Distinct(StringComparer.OrdinalIgnoreCase)];

    public bool IsOnline(string role) => Catalog.IsOnline(ModelOf(options, role));

    /// <param name="lane">The place on the graphics card, for when it is needed.</param>
    public Seat For(string role, int lane) =>
        IsOnline(role) ? new OnlineSeat(client ?? throw new InvalidOperationException("The online models are not ready."), online[ModelOf(options, role)], options)
        : new LocalSeat(engine ?? throw new InvalidOperationException("There is no model on the graphics card."), engine[lane]);

    public int ContextOf(string role) => IsOnline(role) ? online[ModelOf(options, role)].Context : engine?.ContextSize ?? options.ContextSize;

    /// <summary>Empties every lane of the graphics card.</summary>
    public async Task Clear()
    {
        if (engine != null) for (var i = 0; i < Team.LanesFor(options); i++) await engine.Clear(engine[i]);
    }
}
