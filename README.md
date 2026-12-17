# Pixel Relay

Crop, resize, compress, and convert images or remove their backgrounds. Preview one image, save the edits as a workflow, and download the whole batch as a ZIP.

![Light tool catalog and dark preview comparing a coffee cup photo with its transparent cutout](docs/screenshots/image-tools-themes.png)

## Tools

- **Crop and resize** by dragging a frame, setting exact dimensions, or choosing a maximum edge.
- **Compress** to a target size in KB. Auto tries WebP and keeps the original if an unedited image would grow.
- **Convert** between formats including JPEG, PNG, WebP, AVIF, and TIFF. PNG and WebP can preserve transparency. Animated images export as a single frame.
- **Remove backgrounds** by following the backdrop color inward from the edges or detecting the main subject. Refine the cutout with a brush.

## Run locally

```sh
docker compose up --build
```

Open [Pixel Relay](http://127.0.0.1:49494). Previews expire after one hour and batches after one day by default.

## Credits

Subject detection runs locally with Qin et al.'s U²-Net, trained on 10,553 images with marked subjects from DUTS-TR. [Paper](https://xuebinqin.github.io/U2Net_PR_2020.pdf#page=7) · [Model weights](https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2netp.onnx)
