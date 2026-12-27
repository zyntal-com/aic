---
extensions: .css, .scss, .sass, .less
words: css, scss, sass, less, stylesheet, styling, tailwind, bootstrap, responsive, layout, theme, design
---
## CSS
- Use what the project has: its framework (Bootstrap, Tailwind), its variables and its naming. Look for an existing class before writing a new one.
- Custom properties for colours, spacing, fonts and radius, on :root. Dark mode by changing only those, with prefers-color-scheme or light-dark() and color-scheme.
- Low specificity: classes, no ids, no !important, no long chains. @layer to put order in larger style sheets, native nesting at most two deep.
- Layout with grid for two directions and flexbox for one, `gap` instead of margins between children, no floats, no fixed heights around text.
- Mobile first: the base is the small screen, min-width queries add to it. Container queries for components, clamp() for sizes that flow, minmax() and auto-fit for grids.
- rem for text and spacing, ch for the width of a text (about 65ch), unitless line-height, logical properties (margin-inline, padding-block). dvh instead of vh on phones.
- Accessible: contrast of at least 4.5:1, a visible :focus-visible, targets of at least 24 by 24 pixels, nothing that only appears on hover, prefers-reduced-motion respected.
- Animate only transform and opacity. No `transition: all`.
- Images: max-width 100%, height auto, aspect-ratio against jumping content, object-fit.
- box-sizing: border-box everywhere. No vendor prefixes for what all browsers support.
