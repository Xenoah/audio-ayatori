using AudioAyatori.Core.Validation;

namespace AudioAyatori.Core.Compilation;

public sealed class GraphCompilationException : InvalidOperationException
{
    public GraphCompilationException(GraphValidationResult validationResult)
        : base(CreateMessage(validationResult))
    {
        ValidationResult = validationResult;
    }

    public GraphValidationResult ValidationResult { get; }

    private static string CreateMessage(GraphValidationResult validationResult)
    {
        ArgumentNullException.ThrowIfNull(validationResult);

        var errors = validationResult.Errors.Select(issue => issue.Message);
        return "The audio graph cannot be compiled: " + string.Join(" ", errors);
    }
}
