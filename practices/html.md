---
extensions: .html, .htm, .cshtml, .razor, .phtml, .vue, .svelte
words: html, webpage, website, page, form, frontend, seo, accessibility
---
## HTML
- Semantic elements: header, nav, main (one), section with a heading, article, footer. button for actions, a for places. A div only when nothing else fits.
- One h1, and headings without skipped levels. lang on html, meta charset and viewport, a unique title and description.
- Forms: a label for every field, the right type, autocomplete and inputmode, fieldset with legend for groups, errors as text next to the field and linked with aria-describedby. Validate on the server as well.
- Images with alt (empty for decoration), width and height, loading="lazy" below the fold. The most important image is not lazy.
- ARIA only when HTML has no element for it. dialog, details and popover exist. Everything works with the keyboard, in a logical order.
- No inline styles or scripts. Escape everything that comes from data. rel="noopener" on links with target="_blank".
