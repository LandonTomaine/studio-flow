# Third-party material

The notices below apply only to the named components. This source distribution includes no Studio Flow license or bundled runtime.

| Component | Source and notice |
| --- | --- |
| [Grill Me](docs/working/vendor/grill-me.md) and [Grilling](docs/working/vendor/grilling.md) | Unmodified [Matt Pocock skills](https://github.com/mattpocock/skills/tree/dc4eb4d7e5e8c7a6720fb10d7823984ad11b49bf/skills/productivity). Keep the [MIT notice](docs/working/vendor/matt-pocock-skills-LICENSE.txt) with both files. [Fixture checks](tools/bootstrap-example.test.mjs) verify all three hashes. |
| Markdig 1.6.0 | [Markdown renderer](https://github.com/xoofx/markdig/tree/8b4ffd59be3c5d7e80b5c097ec384e7c583ceb0f) restored by NuGet. See the [BSD 2-Clause notice](tools/markdig-notice.txt). |

The SVGs are project drawings. The demo template contains placeholders. [Inspiration](docs/about-sources.md) links to other work for context.

Builds restore dependencies from the [central versions](Directory.Packages.props) and [npm lock](package-lock.json). The launcher can fetch the pinned SDK from Microsoft with confirmation. The optional [source scan](tools/scan-source.ps1) downloads a checksum-pinned Gitleaks executable for temporary use. Review all dependency notices separately before distributing any built app, runtime or development tools.
