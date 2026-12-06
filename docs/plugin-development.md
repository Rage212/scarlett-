# Develop a Scarlett declarative plugin

The experimental branch serves its plugin catalogue from [plugins/catalogue.json](../plugins/catalogue.json). Scarlett reads it on demand from Settings → Plugins → Browse repository catalogue. See Battery Glance there for a working example.

A catalogue entry has exactly six fields.

```json
{
  "api": 1,
  "id": "battery-glance",
  "version": "1.0.0",
  "name": "Battery Glance",
  "description": "Show the current battery percentage on the overlay Plugins tab.",
  "permission": "battery.read"
}
```

Use a stable lowercase ID made up of ASCII letters, digits and hyphens, up to 48 characters. Use a three-part numeric version and increase it when updating a plugin. The name and description can be up to 64 and 240 characters respectively. A manifest that fails validation is excluded from the catalogue.

The existing API supports declarative entries with one of three permissions.

| Permission | Host capability |
| --- | --- |
| `none` | Display the plugin's description. |
| `battery.read` | Display the battery percentage provided by Scarlett. |
| `lossless-scaling.open` | Ask Steam to launch Lossless Scaling (app 993090). Steam controls access. |

A new entry can reuse those capabilities without rebuilding Scarlett. Adding a capability requires an implementation and review in the host. The catalogue accepts data and has no executable payload support. Installation and updates require confirmation, and an installed or updated plugin starts disabled. Enable it in Settings → Plugins and optionally pin it to the overlay top bar. Safe mode disables active plugin entries without deleting their settings.

Run `dotnet test Scarlett.Tests/Scarlett.Tests.csproj` for manifest validation tests. On Windows, install the entry from the catalogue, enable it, pin it and use LB/RB to verify it appears in the overlay. Verify disabling and safe mode remove it from the overlay. Treat executable plugins, signing and external repositories as future API work.
