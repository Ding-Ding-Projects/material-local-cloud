# Privacy and safety

## What the engine does not do

- It does not contact AWS or any other service. A test refuses outbound connections in the engine.
- It does not send usage data, crash reports or analytics.
- It listens on loopback by default, so other machines cannot reach it.

## What it does store

Everything lives in the data folder, `%LOCALAPPDATA%\MaterialLocalCloud\engine`. Secrets at rest are
encrypted with a key kept in that folder. The connection file with the local keys is readable only by
your Windows account and is deleted when the engine stops.

## What it is not

Material Local Cloud is a development equivalent. It is not a certified security product, it does not
reproduce the real service's isolation, and it must not hold real secrets or production data.

## Not affiliated with Amazon

This project is not affiliated with, endorsed by or connected to Amazon Web Services. It uses no AWS
logos, icons or console layouts. "AWS" appears only to say which API the engine answers.

## Documentation website

The website sets no cookies and loads no remote fonts, scripts or analytics. Your language, theme and
reading progress are stored in your own browser's local storage and never leave it. The only network
request it can make is an optional check for the latest release.
