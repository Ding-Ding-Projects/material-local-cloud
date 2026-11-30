# Notifications

`Features/Notifications` holds the hub (history, filters, quiet hours), the toast stack and the runtime that joins
features to the window. `Pages/Notifications` is the centre: filters by kind, unread-only, search with regex and case
switches, mark read, delete, clear, and the delivery settings with reset.

- Every notice is recorded in `notifications.json` in the profile and survives a restart.
- Toasts never take focus, errors stay until dismissed, and quiet hours (which may cross midnight) hide toasts while still
  recording. Errors can break through quiet hours (default on).
- Reduced motion removes the toast entrance animation.
- Check: `dotnet run --project tests/LocalCloud.Features.B` (20 notification checks).
- Gap: the shell's own `Notify` does not yet feed the hub; that waits for the shell feature seam.
