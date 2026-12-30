# Original NightDriveRadio 2.5D video candidates

R3 is a source-art animation, not photographed driving footage, not 3D geometry and not a generative video model. Original project art: assets/cockpit.png (wet), cockpit-dry.png (dry), cockpit-snow.png (snow). No third-party footage, network downloads or audio used.

Each frame is reprojected from a proxy depth field obtained by intersecting the perspective ray with a ground plane, lateral facade planes and a distant sky plane. Different depths move at different rates; the camera translates forward at a nominal 0.50 m/s. This number is a proxy camera-distance parameter, not a measured scene distance. Hand-traced per-image masks keep the interior and mirror fixed. Potential duplicate cabin sampling is restored from the original layer near the windshield boundaries. Wet rain streaks and snow particles have separate screen-relative motion. Dry is clear. A final slow editorial dissolve restores first frame; there is no reverse drive. The loop is a stylized ambient crawl rather than full-speed driving.

R1 high-displacement candidate rejected because facades curved and cars distorted. R2 removed nonlinear local perspective damping; R3 limits displacement to 6.2m proxy before dissolve. Remaining limitations: small boundary blending, editorial reset visible on attentive viewing, fixed reflected scene within each mirror, speedometer needles stationary. This is intentionally a restrained fallback rather than pretending continuous real road footage.

Reproduce from repository root: python docs/GenerateMotion.py (writes Work/GeneratedMotion only; review candidates before manually copying to assets).
Python dependencies: pillow, numpy, imageio_ffmpeg. CPU only, one 2-thread ffmpeg encoder at a time; no external downloads or GPU. Preview-only: python docs/GenerateMotion.py --preview
Storyboards show actual rendered source frames at 0,4,8,12.1 seconds.

Bundled asset names: drive-rain.mp4, drive-dry.mp4, drive-snow.mp4. 1280×720, 24 FPS, H.264, 14 seconds per clip; exact one video stream, no audio. The retimed projection is original derived from our own source artwork. No third-party footage was accepted.
