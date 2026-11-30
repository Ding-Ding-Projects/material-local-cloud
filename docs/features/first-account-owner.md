# First account owner

## Decision for the desktop app

The desktop app has no sign-in and no accounts. It runs as the operating-system user who started it, and the status bar and title bar show the fixed local account `000000000000` that the engine reports. There is therefore no first-account moment to guard: nobody can register ahead of the person who installed the app, and no setup code is needed.

The rule that the first person to register on a fresh install becomes its owner applies to the hosted forms of the product (the web app and the appliance image), where a network can reach an empty install. That work belongs to those forms and is recorded in their own inventories. It is not a gap in the desktop app, and it is not waived: if the desktop app ever gains accounts, this decision is reopened and the owner-setup flow is built first.

## What is checked

- The Home page and the account menu show the one local account and its engine key; there is no registration or sign-in control anywhere in the app.
- The decision is recorded in the feature inventory row `first-account-owner` with the state `partial`, because the owning confirmation of this decision has not been given yet.
