namespace AudioAyatori.Core.Validation;

public sealed class GraphValidationResult
{
    public GraphValidationResult(IReadOnlyList<GraphValidationIssue> issues)
    {
        Issues = issues ?? throw new ArgumentNullException(nameof(issues));
    }

    public IReadOnlyList<GraphValidationIssue> Issues { get; }

    public IEnumerable<GraphValidationIssue> Errors =>
        Issues.Where(issue => issue.Severity == GraphIssueSeverity.Error);

    public IEnumerable<GraphValidationIssue> Warnings =>
        Issues.Where(issue => issue.Severity == GraphIssueSeverity.Warning);

    public bool IsValid => !Errors.Any();
}
