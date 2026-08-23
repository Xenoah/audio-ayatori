namespace AudioAyatori.Core.Compilation;

public sealed record CompiledRenderMix(
    Guid RenderNodeId,
    IReadOnlyList<CompiledAudioRoute> Inputs)
{
    public bool RequiresMixing => Inputs.Count > 1;
}
