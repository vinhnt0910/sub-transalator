PS5 Subtitle 1.0.4
==================

Translates PS5 game subtitles and menus to Vietnamese and shows them on an Android / Google TV over the game.

Contents
--------
app\Ps5SubTranslator.exe        PC app (self-contained: no .NET install needed)
app\tv\PS5-Subtitle-TV.apk      TV app 1.6 (installed from the PC app, tab "Ket noi")
app\bridge\                     PS5 Remote Play bridge (receives the PS5 picture)
app\tools\adb.exe               Android Debug Bridge, used to install the TV app
app\profiles\                   General translation standard and game profiles (copied to the user folder on first start)
app\Models\                     Text recognition model (PaddleOCR)
app\licenses\                   Third-party licenses and the bridge source code

Requirements
------------
- Windows 10 (2004) or Windows 11, 64-bit.
- Windows English language pack with OCR (Settings > Time & language > Language: English).
- An AI key in a user environment variable: ANTHROPIC_API_KEY (or GROQ_API_KEY / GEMINI_API_KEY).
- PS5 with Remote Play enabled, on the same home network.
- Android TV / Google TV with Developer options > USB / network debugging turned on (only to install the TV app).

First start
-----------
1. Unzip anywhere (for example C:\PS5 Subtitle) and run app\Ps5SubTranslator.exe.
2. Tab "Ket noi" > pair the PS5 (PSN sign-in, Account-ID, PIN from the PS5). The PS5 address is remembered.
3. Same tab > type the TV IP > "Cai / cap nhat app TV". The TV app opens and connects to the PC by itself.
4. Phone remote: open the address shown in the app (http://<pc>:8787/remote) and add it to the home screen.
5. Pick the game profile, press "Bat dau dich". The game's subtitle size is measured on the first lines and saved.

Your data
---------
Settings, pairing keys, game profiles, glossaries and translation caches live in
%LOCALAPPDATA%\Ps5SubTranslator. Updating the app (replacing the app folder) keeps them.

Updating
--------
Close the app, replace the app folder with the new one, start it, then press "Cai / cap nhat app TV" once.

Third-party software
--------------------
- ps5bridge is built on chiaki-ng (GNU AGPL v3). Its source is in app\licenses\ps5bridge-source and the license in
  app\licenses\tmremoteplay-COPYING.txt (the chiaki-ng license).
- adb is part of the Android SDK Platform-Tools (see app\licenses\adb-NOTICE.txt).
- TV fonts (Be Vietnam Pro, Nunito, Montserrat, Lora, Alegreya) are under the SIL Open Font License (app\licenses).
- Text recognition model: PaddleOCR (Apache 2.0).
