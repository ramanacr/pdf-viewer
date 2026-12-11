# Google Play: store settings

The listing **text and images** are in [`fastlane/metadata/android/en-US/`](../../fastlane/metadata/android/en-US/),
the one source that Google Play (copied in by hand) and F-Droid / IzzyOnDroid (read directly) use.
This folder holds the Play Console settings that are not in that layout. How to release:
[docs/android-release.md](../../docs/android-release.md).

## Main store listing

| Play Console field | Value | Source |
|---|---|---|
| App name (30) | `PDF Viewer - Fill & Annotate` (28) | `fastlane/.../title.txt` |
| Short description (80) | 75 characters | `fastlane/.../short_description.txt` |
| Full description (4000) | about 2150 characters | `fastlane/.../full_description.txt` |
| App icon, 512 × 512 PNG | `images/icon.png` | made from `assets/app_icon.png` (rendered from `assets/app_icon.svg`, original project art) by `scripts/android_store_images.ps1` |
| Feature graphic, 1024 × 500 PNG, 24-bit RGB (no alpha) | `images/featureGraphic.png` | `scripts/android_feature_graphic.py` (the icon, the name, two lines and the first phone screenshot) |
| Phone screenshots (2 to 8) | `images/phoneScreenshots/01…08.png`, 1080 × 2160, 24-bit RGB | Android 9 emulator, lossless PNG, taken by `src/PdfViewer.Android/e2e/store/shots.sh` |
| Release notes (500 each) | `changelogs/<versionCode>.txt`: 1 for 0.1 … 5 for 0.5 (on-page text editing) | |

The screenshots are taken by `src/PdfViewer.Android/e2e/store/shots.sh`, one Maestro flow per
screenshot (reading, the Tools sheet, comments, form filling, organize pages, read mode, search,
night pages). The emulator's screen is set to 1080 × 2160 (`hw.lcd.height = 2160`,
`hw.lcd.density = 440` in the AVD's `config.ini`), because Play allows at most 2:1 between the long
and the short side; the status bar is in demo mode (12:00) and the navigation bar is hidden. Each
capture is flattened to 24-bit RGB, because Play refuses an alpha channel in screenshots and the
feature graphic (only the 512 icon may be 32-bit). The document in them is
`samples/SampleDocument.pdf`, made with the engine's own API. Run the script again after a UI change.

## Store settings

| Field | Value |
|---|---|
| App or game | App |
| Free or paid | Free |
| Category | **Productivity** (alternative: Tools) |
| Tags (up to 5) | PDF viewer, PDF editor, Document viewer, Forms |
| Email address | a contact address that the owner reads (Play shows it publicly) |
| Website | https://ramanacr.github.io/pdf-viewer/ |
| Privacy policy | https://ramanacr.github.io/pdf-viewer/privacy/ |

The privacy policy URL is the site's base URL (GitHub Pages project site, `ramanacr.github.io/pdf-viewer`)
plus the page's `permalink: /privacy/` (`docs/privacy.md`); it returns HTTP 200. It has an Android
section.

## App content (other declarations)

| Declaration | Answer |
|---|---|
| Privacy policy | the URL above |
| Ads | No, the app does not contain ads |
| App access | All functionality is available without special access (no login) |
| Content rating | see [data-safety.md](data-safety.md#content-rating-questionnaire-iarc) |
| Target audience | 18 and over (a general document tool; not designed for children, so the Families policy does not apply) |
| Data safety | see [data-safety.md](data-safety.md) |
| Government app | No |
| Financial features | None |
| Health | No health features |
| News app | No |
| Advertising ID | No (the app does not use it; it has no permission at all) |

## Before the first upload, check

1. The launcher label in the app is "PDF Viewer" (since 0.5.1). Play shows the store name above;
   the label on the phone is set in `PdfViewer.Android.csproj` (`ApplicationTitle`),
   `AndroidManifest.xml` and the `Label` of `MainActivity` and `DocumentWindowActivity`.
