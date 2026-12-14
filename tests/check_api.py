# Checks image exports and batch recovery against a running server.

import io
import json
import os
import struct
import time
import unittest
import urllib.request
import uuid
import zipfile
import zlib


BASE = os.environ.get("PHOTO_BATCH_URL", "http://127.0.0.1:49494")


def source_png():
    def chunk(kind, value):
        return struct.pack(">I", len(value)) + kind + value + struct.pack(">I", zlib.crc32(kind + value))

    width, height = 640, 480
    header = struct.pack(">2I5B", width, height, 8, 2, 0, 0, 0)
    rows = (b"\0" + bytes([235, 131, 75]) * width) * height
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def call(path, fields=None, files=(), post=False):
    headers = {}
    data = None
    if fields is not None or files:
        boundary = uuid.uuid4().hex
        parts = []
        for label, value in (fields or {}).items():
            parts.append(f'--{boundary}\r\nContent-Disposition: form-data; name="{label}"\r\n\r\n{value}\r\n'.encode())
        for label, name, value in files:
            parts.append(f'--{boundary}\r\nContent-Disposition: form-data; name="{label}"; filename="{name}"\r\nContent-Type: image/png\r\n\r\n'.encode() + value + b"\r\n")
        parts.append(f"--{boundary}--\r\n".encode())
        data = b"".join(parts)
        headers["Content-Type"] = f"multipart/form-data; boundary={boundary}"
    request = urllib.request.Request(BASE + path, headers=headers, data=data, method="POST" if post or data is not None else "GET")
    with urllib.request.urlopen(request, timeout=10) as response:
        content = response.read()
        return json.loads(content) if "application/json" in response.headers.get("Content-Type", "") else content


def completed(path):
    for _ in range(70):
        batch = call(path)
        if all(image["state"] in ("Ready", "Failed") for image in batch["images"]):
            return batch["images"]
        time.sleep(0.2)
    raise AssertionError("Batch did not finish")


class BatchTest(unittest.TestCase):
    def test_manual_crop_formats_and_combined_archive(self):
        paths = []
        for output_format, signature in (("avif", b"ftypavif"), ("gif", b"GIF"), ("bmp", b"BM"),
                                         ("tiff", b"II"), ("jpeg", b"\xff\xd8"), ("webp", b"RIFF")):
            recipe = dict(format=output_format, sizes="custom", maxEdge=160, crop="manual", quality=90,
                          removeBackground=False)
            if output_format in ("jpeg", "webp"):
                recipe["targetKB"] = 1
            crops = [dict(x=.25, y=0, width=.5, height=.5)]
            batch = call("/api/batches", {"recipe": json.dumps(recipe), "crops": json.dumps(crops)},
                         [("files", "crop.png", source_png())])
            paths.append(batch["id"])
            path = "/api/batches/" + batch["id"]
            image = completed(path)[0]
            self.assertEqual("Ready", image["state"], (output_format, image["error"]))
            output = image["outputs"][0]
            self.assertEqual((160, 120), (output["width"], output["height"]))
            data = call(path + "/outputs/" + output["id"])
            self.assertIn(signature, data[:16])
            if "targetKB" in recipe:
                self.assertLessEqual(len(data), 1024)
        with zipfile.ZipFile(io.BytesIO(call("/api/batches/zip?id=" + "&id=".join(paths)))) as archive:
            self.assertIsNone(archive.testzip())
            self.assertEqual(6, len(archive.namelist()))

    def test_extra_formats_and_browser_previews(self):
        formats = {"ico":"ico", "jp2":"jp2", "jxl":"jxl", "psd":"psd", "qoi":"qoi", "tga":"tga",
                   "tiff":"tif", "webp-lossless":"webp", "png8":"png"}
        for fmt, ext in formats.items():
            with self.subTest(fmt=fmt):
                recipe = dict(format=fmt, sizes="custom", maxEdge=128, crop="fit", quality=80, removeBackground=False)
                created = call("/api/batches", {"recipe": json.dumps(recipe)}, [("files", "test.png", source_png())])
                path = "/api/batches/" + created["id"]
                image = completed(path)[0]
                self.assertEqual("Ready", image["state"], image["error"])
                output = image["outputs"][0]
                url = path + "/outputs/" + output["id"]
                raw = call(url)
                self.assertEqual(len(raw), output["bytes"])
                preview = call("/api/source-preview", files=[("file", "sample." + ext, raw)])
                self.assertTrue(preview.startswith(b"\x89PNG"))
                self.assertEqual((128,96), struct.unpack(">II", preview[16:24]))

    def test_failed_file_preserves_ready_outputs_and_can_be_replaced(self):
        recipe = dict(format="png", sizes="both", crop="fit", quality=82, removeBackground=False)
        png = source_png()
        batch = call("/api/batches", {"recipe": json.dumps(recipe)}, [
            ("files", "good.png", png),
            ("files", "broken.png", b"invalid PNG"),
        ])
        path = "/api/batches/" + batch["id"]
        images = completed(path)
        ready = next(image for image in images if image["state"] == "Ready")
        failed = next(image for image in images if image["state"] == "Failed")
        outputs = {item["id"] for item in ready["outputs"]}
        self.assertEqual({(640, 480), (400, 300)}, {(item["width"], item["height"]) for item in ready["outputs"]})

        image_path = path + "/images/" + failed["id"]
        call(image_path + "/retry", post=True)
        self.assertEqual(2, next(image for image in completed(path) if image["id"] == failed["id"])["attempts"])
        call(image_path + "/replace", files=[("file", "replacement.png", png)])
        images = completed(path)
        self.assertTrue(all(image["state"] == "Ready" for image in images))
        self.assertEqual(outputs, {item["id"] for image in images if image["id"] == ready["id"] for item in image["outputs"]})
        with zipfile.ZipFile(io.BytesIO(call(path + "/zip"))) as archive:
            self.assertIsNone(archive.testzip())
            self.assertEqual(4, len(archive.namelist()))


if __name__ == "__main__":
    unittest.main()
