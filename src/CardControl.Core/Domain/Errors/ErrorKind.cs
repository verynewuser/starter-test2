namespace CardControl.Core.Domain.Errors;

public enum ErrorKind
{
    Validation,
    Forbidden,
    NotFound,
    Conflict,
    Unprocessable,
    DependencyUnavailable,
    DependencyTimeout,
    Unexpected,
}
