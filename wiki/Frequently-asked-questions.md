# Frequently asked questions

## Does it talk to AWS?

No. The engine opens no outbound connection.

## Is it ready to use?

No. See the roadmap and the service guides for what is built.

## Does it need administrator rights?

No for building with portable downloads and for the installer. Installing tools with Chocolatey asks
Windows for permission once, and declining falls back to portable downloads.

## Can other computers reach it?

Only if you start the engine with `--allow-lan`. The default is this PC only.
