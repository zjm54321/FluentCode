# Offline Mermaid renderer

- Mermaid **12.4.1** (2026-12-15), MIT, https://github.com/mermaid-js/mermaid/tree/v12.4.1
- Distribution: https://registry.npmjs.org/mermaid/-/mermaid-12.4.1.tgz
- npm integrity (verified before extracting): `sha512-8uCLCSeow+N6CrNzAB54lbNFipC1DOPXZeOTeSlfvJaNUohg0A9eebmJNxs4Ik/OyEDqmF2thvyCzkwkmNnTtg==`
- Distribution SHA-256: `451500a73f3f24f6c973ba489dd12cdefa393511d14c3425037b5ba022a34dd6`
- `mermaid.min.js` SHA-256: `9b5293fd4b93ee841010d1089147c585d2a29a7f9605070d2a0d8d3c32f90820`
- Upstream prebuilt full browser bundle, unchanged; no dynamic imports (no CDN or runtime npm dependency).
- Mermaid's MIT license is in `LICENSE`; embedded third-party license notices remain in the unmodified bundle.
- The bundle retains its DOMPurify (Apache-2.0/MPL-2.0), regenerator-runtime (MIT), Lodash (MIT), and Cytoscape (MIT) notices verbatim.
- `index.html` and `renderer.js` are the application-owned restricted rasterization adapter.

The renderer uses an independent WebView2 profile, never a session browser. It accepts at most 32K characters and 500 edges, rejects diagram-level configuration directives/frontmatter, uses strict Mermaid sanitization, blocks navigation/new windows/downloads/permissions and all resource requests except these three local assets. CSP denies external resources, connections, inline scripts, frames, forms and objects. The diagram is rasterized (at most 2000×2000) before crossing back into the native image view. No graph callbacks are bound. Original code remains available through the native code/copy surface on success and on error.

Diagram rendering is serial, starts only for loaded views, cancels on unload, and closes the temporary WebView after completion. Ordinary Markdown stays native. Theme changes rerender the image; parse errors show readable feedback and expand the original source. External icon/image resources, embedded HTML labels and custom renderer configuration are deliberately not supported.
