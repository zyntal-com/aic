namespace AiCoding.Engine;

enum Fit { Fluent, Works, NoTools, No }

/// <summary>
/// Which kinds of models work here. A model has to be a kind that the engine knows, it has to be able to hold a conversation,
/// and for programming it has to know how to use tools.
/// </summary>
static class ModelKind
{
    /// <summary>These do something else than talk: they search, translate sound, or fill in text at random places.</summary>
    static readonly string[] OtherWork = ["bert", "nomic-bert", "nomic-bert-moe", "jina-bert-v2", "jina-bert-v3", "modern-bert", "neo-bert", "eurobert", "gemma-embedding", "t5", "t5encoder", "clip", "wavtokenizer-dec", "dream", "llada", "llada-moe", "whisper"];

    /// <param name="template">How the model wants a conversation to be written. Null when that is not known.</param>
    public static Fit Judge(string architecture, string? template)
    {
        if (OtherWork.Contains(architecture) || !Gguf.IsSupported(architecture)) return Fit.No;
        if (template == "") return Fit.NoTools;
        // The same choice as in ChatFormat.For.
        if (architecture.StartsWith("gemma4") || architecture.StartsWith("qwen3") || template?.Contains("<param name=") == true || template == null && architecture.StartsWith("minicpm5")) return Fit.Fluent;
        return template == null || template.Contains("tool") ? Fit.Works : Fit.NoTools;
    }

    public static string Sign(Fit fit) => fit switch { Fit.Fluent => "★", Fit.Works => "✓", Fit.NoTools => "?", _ => "✗" };

    public static string Explain(Fit fit, string architecture) => fit switch
    {
        Fit.Fluent => "★ aic speaks the language of this model.",
        Fit.Works => "✓ Should work: aic explains its tools to this model. Not tested.",
        Fit.NoTools => "? Was not taught to use tools, so it can probably talk but not program for you.",
        _ => OtherWork.Contains(architecture) ? "✗ This is not a model to talk with." : $"✗ Our engine does not know this kind ({architecture}).",
    };

    public sealed record Family(string Name, string Architecture, string Search, string About);

    /// <summary>For the tab that explains what works.</summary>
    public static readonly Family[] Families =
    [
        new("MiniCPM5", "minicpm5_moe", "minicpm5", "Small, fast and good at using tools. The best in our tests."),
        new("Qwen 3.5 and later", "qwen35", "qwen3.5", "Many sizes, many versions made for programming, and 256k of context in little memory."),
        new("Qwen 3 Coder", "qwen3moe", "qwen3 coder", "Made for programming, but large: the 30B needs a card with 24 GB or more."),
        new("Qwen 3 Coder Next", "qwen3next", "qwen3 coder next", "Very large. For PCs with a lot of shared memory."),
        new("Gemma 4", "gemma4", "gemma 4 it", "From Google. Neat code, and 256k of context in little memory."),
        new("Devstral and Ministral", "mistral3", "devstral small", "From Mistral, made for programming agents. The 24B needs a large card."),
        new("Qwen 2.5 Coder", "qwen2", "qwen2.5 coder instruct", "Older, but still good at programming. At most 128k of context."),
        new("Llama and models built on it", "llama", "llama instruct", "Very many models. How well they use tools differs a lot."),
        new("gpt-oss", "gpt-oss", "gpt-oss", "From OpenAI. The 20B fits a card with 16 GB with a smaller context."),
        new("GLM", "glm4moe", "glm flash", "Strong at programming, mostly large."),
        new("Nemotron", "nemotron_h", "nemotron nano", "From NVIDIA. Large context in little memory."),
        new("Granite", "granitehybrid", "granite 4", "From IBM. Small and careful with tools."),
        new("LFM", "lfm2moe", "lfm2.5", "Very small and fast, for simple work."),
        new("Phi", "phi3", "phi 4 mini instruct", "From Microsoft. Small."),
    ];

    /// <summary>Good words to search for.</summary>
    public static readonly (string Words, string About)[] Ideas =
    [
        ("qwen3.5 coder", "small programming models with 256k of context"),
        ("minicpm5", "the family of our default model"),
        ("agentic coder", "taught to work with tools, step by step"),
        ("devstral small", "programming agents from Mistral, for 16 GB and more"),
        ("gemma 4 coder", "programming versions of Gemma 4"),
        ("qwen3 coder 30b", "strong, for 24 GB and more"),
        ("coder moe", "large models of which only a part works at a time: fast"),
        ("4b instruct", "for small graphics cards"),
    ];
}
