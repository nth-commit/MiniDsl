# MiniDsl.Yaml

YAML for a [MiniDsl](https://github.com/nth-commit/MiniDsl) language. [SharpYaml](https://github.com/xoofx/SharpYaml) reads the YAML. `YamlLexer` turns it into the language's tokens, so the language's grammar can type the YAML's structure and the expressions its values hold. The binder then checks the YAML as it checks any MiniDsl language: one problem per line, `binding.Read` between nodes, and positions in the YAML.

## Use

The grammar describes the YAML as an indented language. It lists `NEWLINE`, `INDENT` and `DEDENT` among its terminals. A key the grammar quotes is a keyword. Any other scalar is read with the grammar's own terminals:

```ebnf
Query   ::= Section ( NEWLINE Section )*
Section ::= 'from' Name | 'fields' INDENT Field ( NEWLINE Field )* DEDENT | 'where' Expr
Field   ::= Name Expr
Expr    ::= ...
Name    ::= [a-z_] [a-z_0-9]*
```

The lexer writes `Lex`, which calls `YamlLexer.Lex` with an `IYamlTokens<Token>` over the language's own types:

```csharp
[GeneratedLexer("query.ebnf", Terminals = new[] { "NEWLINE", "INDENT", "DEDENT", "Name", "Number" })]
public static partial class QueryLexer
{
    public static partial IReadOnlyList<Token> Lex(string text, Problems problems) =>
        YamlLexer.Lex(text, new YamlTokens(problems));

    private sealed class YamlTokens : IYamlTokens<Token>
    {
        private readonly Problems _problems;

        public YamlTokens(Problems problems) => _problems = problems;

        public Token Layout(YamlLayout layout, YamlSpan span) => new Token(layout switch
        {
            YamlLayout.Newline => TokenKind.Newline,
            YamlLayout.Indent => TokenKind.Indent,
            YamlLayout.Dedent => TokenKind.Dedent,
            YamlLayout.Error => TokenKind.Error,
            _ => TokenKind.EndOfFile,
        }, layout == YamlLayout.Newline ? "\n" : "", Of(span));

        public bool IsKeyword(string text) => QueryLexer.IsKeyword(text);

        public Token Keyword(string text, YamlSpan span) => new Token(TokenKind.Keyword, text, Of(span));

        public IReadOnlyList<Token> LexRange(string text, int start, int length, IList<YamlProblem> problems)
        {
            var own = new Problems { Stage = _problems.Stage };
            var tokens = QueryLexer.LexRange(text, start, length, own);
            foreach (var problem in own.Reported)
            {
                problems.Add(new YamlProblem(new YamlSpan(problem.Span.Start, problem.Span.Length), problem.Message));
            }

            return tokens;
        }

        public YamlSpan SpanOf(Token token) => new YamlSpan(token.Span.Start, token.Span.Length);

        public YamlSpan ExtentOf(Token token) => new YamlSpan(token.Extent.Start, token.Extent.Length);

        public Token Moved(Token token, YamlSpan span, YamlSpan extent) => new Token(token.Kind, token.Text, Of(span), Of(extent));

        public void Error(YamlSpan span, string message) => _problems.Error(Of(span), message);

        private static Span Of(YamlSpan span) => new Span(span.Start, span.Length);
    }
}
```

The parser and the compiler are those of any MiniDsl language. [samples/YamlPlus](https://github.com/nth-commit/MiniDsl/tree/main/samples/YamlPlus) is a query language in YAML, with fields that later fields and `where` use. It has a language server and a playground.

## What it gives

- **Structure.** A mapping or a sequence inside another is a block, `INDENT` to `DEDENT`. The document's own is not. `NEWLINE` comes between two entries of a mapping and between two items of a sequence, flow collections included. So the parser recovers from a broken entry as it does from a broken line.
- **Keys.** A key whose text the grammar quotes is that keyword, whether the YAML quotes it or not. Any other key is read with `LexRange`, as a value is.
- **Values.** A scalar is what the language's `LexRange` reads in its value.
  - A value whose text is in the YAML as it stands is read in place. That covers a plain scalar, and a quoted one without escapes.
  - A value that isn't, such as a folded or literal block or a double-quoted value with escapes, is read on its own. Each token and problem is then moved to where its characters are in the YAML. If the characters can't be matched, they go to the scalar's start.
- **Quotes.** In a quoted scalar, the first and last tokens' extents take in the quotes. A node covers the whole scalar, and the tokens' highlights leave the quotes out.
- **Errors.** YAML that SharpYaml can't read, an alias, and a second document are errors, each with an `Error` token, so the parser reports nothing more for them. An anchor is allowed, and its node reads as usual.
