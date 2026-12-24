# Winluma design system

Winluma uses a native WPF desktop visual system with a graphite dark theme, a cool periwinkle accent and a quiet light theme. `ui/BrandDesign.cs` contains shared color tokens, the original vector mark, common button style and motion primitives. No external visual resources or background animation service is needed.

[Vector mark](../brand/Winluma.svg) · [Light surface](../brand/Winluma-light.svg) · [Dark surface](../brand/Winluma-dark.svg) · [Social preview](../brand/social-preview.png)

## Foundation tokens

| Token | Dark | Light | Use |
|---|---|---|---|
| Background | `#15171C` | `#F3F5F8` | Workspace |
| Rail | `#101217` | `#E8EDF3` | Navigation, header and status bar |
| Surface | `#1D2027` | `#FFFFFF` | Content panels |
| Border | `#353A44` | `#D5DCE6` | Dividers and boundaries |
| Text | `#EEF0F5` | `#202631` | Titles and body |
| Muted | `#AAB4C2` | `#586679` | Details |
| Accent | `#A5B9FF` | `#314FB8` | Selected controls and activity |
| Tint | `#282D47` | `#E4EAFF` | Active surfaces |

## Typography, spacing and iconography

Use Segoe UI for the window and controls. Page headings use 30 device-independent pixels, sections 16–18, body 13–14, supporting text 10–12. Prefer wrapping to clipping for headings and localized copy. Cards use 8 DIP radii, 16×13 DIP padding and 12 DIP vertical gaps; actions use 6 DIP radii with 32 DIP minimum height. Content has 28 DIP horizontal margins and a 1200 DIP maximum width. Segoe MDL2 Assets supplies consistent single-color navigation icons. The original line mark combines a W-shaped stroke and a terminal diagonal; it is drawn in WPF from a native path and scales without bitmap interpolation.

## Navigation and operation states

The native window uses a 220 DIP expanded rail and a 68 DIP compact rail. Below 940 DIP width it adapts automatically. The menu toggle controls the expanded and compact modes while sufficient space is available. Compact controls retain accessible automation names and tooltips. An active navigation item has a tinted surface and accent icon/text. The header contains the active section, search with Ctrl+K shortcut and settings shortcut. The bottom status bar describes local processing or current activity.

The first-run welcome panel is non-blocking. Selecting a language and preferred scenario cannot apply a Windows optimization. The saved scenario selects an editable profile only. The home scanner reads the existing diagnostic provider and remains active while that provider is actually running. It displays an indeterminate arc plus the set of diagnostic areas and includes the cancellation action. It never displays a synthetic completion percentage.

## Motion

| Interaction | Duration | Behavior |
|---|---|---|
| Button hover | 120 ms | Brief tinted overlay fades in/out |
| Button press | Immediate | Opacity feedback while pressed |
| Section navigation/result transition | 200 ms | Quadratic ease-out opacity transition |
| Diagnostic scanner | 1500 ms/revolution | Rotating arc while the scan view is loaded and window active |

`SystemParameters.ClientAreaAnimation` and `SystemParameters.HighContrast` gate motion. When Windows requests reduced motion, button feedback is immediate, page transitions are static, and activity uses the textual status/static scanner rather than a fake percentage. Diagnostic arc motion stops when the panel unloads or the window deactivates. The footer indeterminate animation also pauses when the window is inactive. The scan itself continues asynchronously according to the user's request.

## Accessibility and quality criteria

Keep visible keyboard focus, disabled-state opacity, descriptive automation names, text labels/tooltips for icon-only actions, and separate explicit confirmation for any system mutation. DPI adaptation uses WPF device-independent layout. Do not use a fabricated PC-health score, or conflate absence of information with a verified healthy result. The design supports an ongoing migration of section-specific layouts, including recommendation rows, profile cards and detailed operation progress.
