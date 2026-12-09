using CheeseGit.App.Syntax;
using CheeseSolutions.Avalonia;

namespace CheeseGit.App.Theming;

/// <summary>The suite code colour (CheeseHub ADR 0017) each highlighting category is drawn in.</summary>
public static class SyntaxColors
{
    /// <summary>The <see cref="ThemeKeys"/> key for <paramref name="category"/>.</summary>
    public static string Key(SyntaxCategory category) => category switch
    {
        SyntaxCategory.Keyword => ThemeKeys.SyntaxKeyword,
        SyntaxCategory.StringLiteral => ThemeKeys.SyntaxString,
        SyntaxCategory.Comment => ThemeKeys.SyntaxComment,
        SyntaxCategory.Number => ThemeKeys.SyntaxNumber,
        SyntaxCategory.Function => ThemeKeys.SyntaxFunction,
        SyntaxCategory.Type => ThemeKeys.SyntaxType,
        SyntaxCategory.Meta => ThemeKeys.SyntaxMeta,
        // The suite has nine code colours; CheeseGit's finer categories share them.
        SyntaxCategory.Tag => ThemeKeys.SyntaxKeyword,
        SyntaxCategory.Attribute => ThemeKeys.SyntaxType,
        SyntaxCategory.Operator or SyntaxCategory.Punctuation => ThemeKeys.SyntaxPunctuation,
        _ => ThemeKeys.SyntaxPlain,
    };
}
