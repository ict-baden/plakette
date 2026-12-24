Plakette for Linux (X11; on Wayland through XWayland)
=====================================================

Run without installing:    ./Plakette
Set up for this user (application menu, command "plakette", double-click on .plakette files,
plakette: links of a Setzerei):
                           ./install.sh
Remove again:              ~/.local/opt/plakette/install.sh --remove

Needs glibc 2.34 or later (Ubuntu 22.04, Debian 12 and newer) and, usually already installed:
libX11, libXrandr, libXi, libXcursor, libXext, libXfixes, libICE, libSM, fontconfig, OpenSSL 3 and ICU. Without ICU or OpenSSL Plakette does not start.
  Debian/Ubuntu:  sudo apt install libx11-6 libxrandr2 libxi6 libxcursor1 libxext6 libxfixes3 libice6 libsm6 libfontconfig1 libssl3
                  plus ICU, e.g. libicu72 (apt-cache search --names-only '^libicu[0-9]+$' shows the name)
  Fedora:         sudo dnf install libX11 libXrandr libXi libXcursor libXext libXfixes libICE libSM fontconfig openssl-libs libicu

Printing: Plakette sends the printer data unchanged, in the printer's language (ZPL by default). Over the
network (TCP 9100) and to a file it needs nothing else. For a system queue it uses the CUPS commands lp and
lpstat (Debian/Ubuntu: cups-client); the queue must pass the data through raw, without a printer driver.
Only the language Raster (printers without a label language) prints through the queue's own driver.
Command line without a window:  plakette --help
Details: https://github.com/ict-baden/plakette/blob/main/docs/installation.md
Licence: LICENSE.txt (MIT), third-party licences: THIRD-PARTY-NOTICES.txt
Deutsch: LIESMICH.txt
