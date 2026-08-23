namespace AudioAyatori.Core.Validation;

public sealed record GraphValidationIssue(
    GraphIssueSeverity Severity,
    string Code,
    string Message,
    Guid? NodeId = null,
    Guid? ConnectionId = null);
