Neutraled {{VERSION}} - an Everest-style mod manager / API for DELTARUNE
============================================================

This release package contains only two directories:

  install/   the installer (single self-contained exe, no separate .NET install needed)
  src/       sources + runtime payload (api/ docs/ lang/ fonts/ tools/ ... plus the builder/ gui/ studio/ mapedit/ sources)

Install
-------
Keep install/ and src/ side by side at the same level, then run:

  install\ntl-gui.exe --install                              auto-detect the Steam game directory
  install\ntl-gui.exe --install --game "D:\...\DELTARUNE"    specify the game directory manually

The installer copies the contents of src/ into <game>\Neutraled\ and copies itself to <game>\Neutraled\bin\.

After installation (all under <game>\Neutraled\bin\):

  ntl-gui.exe                  opens the manager GUI (the only exe the user needs to launch directly)
  ntl-gui.exe mapedit          opens the map / battle / dialogue editor
  ntl-gui.exe studio           opens the Studio script editor
  ntl-gui.exe --deploy-all     deploys all chapters and starts the game
  ntl-gui.exe --web            opens the web UI (pick chapters / manage mods in a browser)
  ntl-gui.exe --help           full command list

Uninstall / restore
-------------------
  <game>\Neutraled\bin\ntl-gui.exe --uninstall

Notes
-----
* install\ntl-gui.exe is a self-contained single file: the .NET runtime and the native image
  processing libraries are all packed inside the exe, so no DLLs need to sit next to it.
* To build from source (needs the .NET 9 SDK) you also need the UTMT dependencies
  (UndertaleModLib.dll / Underanalyzer.dll / Newtonsoft.Json.dll / Magick.NET-Q8-AnyCPU.dll).
  Put the UTMT directory at <game root>\UTMT\ or point the NTL_UTMT_DIR environment variable at it,
  then run dotnet build -c Release under src\gui\ (builder / the editor / Studio are all libraries of it).
  When the dependencies are missing the build fails loudly with "UTMT dependency libraries not found"
  and explains both options.
* Documentation starts at src\docs\GETTING-STARTED.md; docs\ contains 12 articles in total.