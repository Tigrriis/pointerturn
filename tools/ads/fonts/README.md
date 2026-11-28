# Fonts for the ad images

The brand's two typefaces, kept here so the ad images come out the same every time they are
made. (Google Fonts serves more than one build of each file, and which one a request gets
varies, which moved the edges of the lettering by a fraction of a pixel from run to run.)

| File | What it is |
|---|---|
| `Inter-latin.woff2` | Inter, variable weight (100 to 900), Latin subset. Version 4.001. Copyright 2016 The Inter Project Authors (https://github.com/rsms/inter) |
| `Outfit-latin.woff2` | Outfit, variable weight (100 to 900), Latin subset. Version 1.100. Copyright 2021 The Outfit Project Authors (https://github.com/Outfitio/Outfit-Fonts) |

Both are as served by Google Fonts, unchanged, and are licensed under the SIL Open Font
License, Version 1.1: https://openfontlicense.org

Latin subset means the letters, figures and punctuation of English and western European
languages. A character outside it would be drawn in a fallback typeface, and
`tools/ads/make_reddit_ads.js` stops if that happens.
