# AndroidExtendDesk

**Use an Android tablet as a wired second monitor for Windows, over USB-C, with low latency.**

Many tablets can't take a video signal over USB-C, so the only screen sharing they offer is wireless, which lags. FreeExtend uses the cable as a
*data* link instead (USB debugging + `adb reverse`), so it works on any tablet: Windows gets a virtual monitor, the GPU encodes it to H.264, the cable
carries it, and the app on the tablet decodes and shows it full screen. Measured: about 30 ms from capture to screen (Galaxy Tab S10 FE, 2304x1440 at 60 Hz).

## Set up

1. **Tablet:** turn on Developer options and **USB debugging**, plug it in with a USB-C *data* cable, accept the prompt.
2. **PC:** get the project (`git clone https://github.com/AntoLupoli/FreeExtendDesk.git`, or download the zip) and double-click **`Setup.cmd`**.

`Setup.cmd` installs what is missing (.NET 8 SDK, `adb`, the virtual monitor driver and, to build the tablet app, a JDK 17 and the Android SDK), installs the
app on the tablet and opens the control window. You only confirm the prompts (administrator permission, license terms). It is safe to run again.

In the window choose the **frame rate** (30, 60 or 90 fps), press **Start streaming**, and drag windows to the right.
Later, open the window with `powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-FreeExtend-Gui.ps1` (add `-Rebuild` after pulling new code).
Prefer a terminal? `powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-FreeExtend.ps1` does the same; Ctrl+C stops it.

## Good to know

- Needs a GPU with a **hardware H.264 encoder** (NVIDIA, AMD or Intel). No CPU-only mode.
- Tested only on an RTX 3050 laptop and a Galaxy Tab S10 FE: other hardware should work but is unverified.
- Laptop with two GPUs? The virtual monitor goes on the card that drives the main screen, which also works on battery. Setup takes care of the rest.
- **90 fps** on an AMD or Intel card uses a 1920x1200 picture (at 2304x1440 the integrated encoder cannot keep up); NVIDIA keeps the full size.
- Remove everything: window > **Settings > Uninstall everything**.

More (troubleshooting, dual-GPU, security, development): [`docs/details.md`](docs/details.md). License: MIT.
