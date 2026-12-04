# Redrawn Luna pack: mapping

	ools/luna-mapping.json maps every pack slot (msn/framecaption/00, ...) to the SVG
it is rendered from, in the hand-drawn set. It was built from the asset package's
manifest-redrawn.json plus the caption sources in editable-source-archive/:

- caption bars: window-variant-geometry/{min,max,small}caption-<scheme>-<active|inactive>-geometry.svg
- caption button faces: caption-face-material/caption-face-<scheme>-<state>.svg
- close button: caption-buttons/<scheme>-close-<state>.svg
- window glyphs: caption-glyphs/{minimize,maximize,restore}-{shared,silver}-geometry.svg

Everything else is picked from the manifest by part name and state, preferring
mode: light records. Build with:

    python tools/build-luna-pack.py --assets <hearth-assets>/optimized-package \
        --mapping tools/luna-mapping.json --out assets/luna.pak --check <current luna.pak>

The rendered pack is 438,673 bytes for 1,176 slots. Slots the mapping cannot cover
fall back to the client's drawn look, which is why the mapping is data, not code.
