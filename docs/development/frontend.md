# Frontend

Use a thin PageModel for input and a Razor view for presentation. Call Application for decisions. [Feature](../../src/StudioFlow.Web/Pages/Work/Feature.cshtml) and its [document partial](../../src/StudioFlow.Web/Pages/Shared/_Document.cshtml) show the pattern.

- Use the [token sheet](../../src/StudioFlow.Web/wwwroot/tokens.css) for color, type, spacing and status. Keep CSS and ES modules with the feature. Share a partial when it repeats.
- Label actions and statuses in words. Use blue for the main action. Distinguish takeover, pause, drain and stop with tinted blue, orange, yellow and red. Keep disabled controls neutral.
- Treat ticket content and Markdown as untrusted. Keep scripts and styles out of Razor markup. Keep the app on loopback.
- [Live updates](../../src/StudioFlow.Web/wwwroot/features/live.js) reread on reconnect. Preserve keyboard focus, the current step, disclosures and unchanged selections. Board filters affect the view only.
- Check core navigation, Feature status and documents at narrow widths. Run [headless smoke](../quality.md) for browser behavior and use named .NET tests for decisions.
