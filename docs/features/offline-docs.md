# Offline documentation

The documentation page reads Markdown articles with no network. It finds a `docs` folder next to the app or in the checkout the app
runs from, or the person can open any folder of Markdown files. Each article is rendered natively as a document: headings,
paragraphs, bullet and numbered lists, quotes, fenced code, tables, and bold, italic, code and link spans. Raw HTML is never
interpreted. Relative links between articles open inside the reader; links with a scheme are shown but never opened.

Search uses the shared search field with its regex builder attached (owner `docs.search`) over title, path and article text.
Parsing is bounded (1 MiB per article, 500 articles) and the inline reader has a timeout on pathological input.

## Gaps

The installer does not yet copy `docs` beside the app (the project file is not edited here), so an installed copy with no checkout
asks the person to open a folder. There is one article per feature; the shell does not yet link each feature page to its article.
Verification: `dotnet run --project tests/LocalCloud.Features.A -- markdown` (also parses every real feature article).
