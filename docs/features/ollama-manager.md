# Ollama manager

Manages the Ollama server running on this computer: connect, list installed models, show a model's details, see which are loaded in memory,
unload one, delete one (with a confirmation that says what is removed), download a model with live progress and cancel, and send a prompt to
a model and watch the reply stream in.

## Local only

The client refuses every address that is not on this computer. `127.0.0.1`, `localhost` and `[::1]` are accepted, anything else
(including look-alike hosts and non-http schemes) is refused before a connection is made. Connections always go to `127.0.0.1` on the
chosen port, no proxy is used and redirects are not followed, so a server cannot send the app elsewhere. Model names are validated before
they are sent.

## Errors

The server's own error text is shown. A malformed streaming line ends the stream with an error instead of being skipped silently.

## Gaps

Creating a model from a Modelfile, copying a model from the page (the client has `CopyAsync`), embeddings, and image input are not built.
The loopback test fake covers the endpoints; no real Ollama server was available to run against on this machine.
Verification: `dotnet run --project tests/LocalCloud.Features.A -- ollama`.
