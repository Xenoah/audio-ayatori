using AudioAyatori.Core.Models;

namespace AudioAyatori.Core.Compilation;

/// <summary>
/// One flattened source-to-render contribution. Multiple routes ending at the
/// same render node are mixed by the audio backend.
/// </summary>
public sealed record CompiledAudioRoute(
    Guid SourceNodeId,
    NodeKind SourceKind,
    Guid RenderNodeId,
    IReadOnlyList<Guid> NodePath,
    IReadOnlyList<Guid> ConnectionPath,
    double GainDb,
    bool Muted);
