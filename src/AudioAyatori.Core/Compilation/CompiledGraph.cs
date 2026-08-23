namespace AudioAyatori.Core.Compilation;

public sealed record CompiledGraph(
    Guid ProfileId,
    IReadOnlyList<CompiledAudioRoute> Routes,
    IReadOnlyList<CompiledRenderMix> RenderMixes);
