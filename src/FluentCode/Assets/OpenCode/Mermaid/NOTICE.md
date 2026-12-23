# Offline Mermaid renderer

- Mermaid **13.0.0** (2026-12-23), MIT, https://github.com/mermaid-js/mermaid/tree/v13.0.0
- Distribution: https://registry.npmjs.org/mermaid/-/mermaid-13.0.0.tgz
- npm integrity (verified before extracting): `sha512-0Uk8PJOpT+swi1Pl+tuja0rpeBFNpC8KXNQwFqyBvggxR3ywmM6fA4JJDSJCTjFvPHSjlly7dsuedjHZR4GGIQ==`
- Distribution SHA-256: `b53f1c4cf2da9c6c17fc1f09c47e5468a53df95b946bf971de53fcd675e0400f`
- `mermaid.min.js` SHA-256: `bf855332d909c8a5ec994c173e012110dea009ff1fc5d562cd736a76d4971bc5`
- Upstream prebuilt full browser bundle, unchanged; no dynamic imports (no CDN or runtime npm dependency).
- Mermaid's MIT license is in `LICENSE`; embedded third-party license notices remain in the unmodified bundle.
- The bundle retains all upstream embedded third-party notices verbatim, including the BSD-3-Clause d3 layout/array/shape notices.
- `index.html` and `renderer.js` are the application-owned restricted rasterization adapter.

The renderer uses an independent WebView2 profile, never a session browser. It accepts at most 32K characters and 500 edges, rejects diagram-level configuration directives/frontmatter, uses strict Mermaid sanitization, blocks navigation/new windows/downloads/permissions and all resource requests except these three local assets. CSP denies external resources, connections, inline scripts, frames, forms and objects. The diagram is rasterized (at most 2000×2000) before crossing back into the native image view. No graph callbacks are bound. Original code remains available through the native code/copy surface on success and on error.

Diagram rendering is serial, starts only for loaded views, cancels on unload, and closes the temporary WebView after completion. Ordinary Markdown stays native. Theme changes rerender the image; parse errors show readable feedback and expand the original source. External icon/image resources, embedded HTML labels and custom renderer configuration are deliberately not supported.
