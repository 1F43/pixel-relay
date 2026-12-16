# Checks upload reuse, history recovery, comparison, and downloading through the browser.

import argparse
import base64
import zipfile
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

parser = argparse.ArgumentParser()
parser.add_argument('url', help='Running local Pixel Relay app')
parser.add_argument('--chrome', help='Path to an installed Chromium browser')
parser.add_argument('--screenshots', type=Path)
args = parser.parse_args()
base = args.url.rstrip('/')
photo = (Path(__file__).parent / 'Fixtures/coffee.jpg').read_bytes()
files = [{'name': name, 'mimeType':'image/jpeg', 'buffer':photo} for name in ('fern.jpg','brick.jpg')]
created = []

def capture(page, name):
    if args.screenshots:
        args.screenshots.mkdir(parents=True, exist_ok=True)
        page.screenshot(path=args.screenshots / (name + '.png'), animations='disabled')

def submit(page, button):
    with page.expect_response(lambda r: r.url == base + '/api/batches' and r.status == 202) as accepted:
        page.get_by_role('button', name=button, exact=True).click()
    response = accepted.value
    job = response.json()
    created.append(job['id'])
    return job, int(response.request.all_headers()['content-length'])

with sync_playwright() as engine:
    browser = engine.chromium.launch(executable_path=args.chrome)
    page = browser.new_page(viewport={'width':850,'height':780}, reduced_motion='reduce')
    try:
        page.goto(base + '/#workflows')
        page.locator('input[type=file]').first.set_input_files(files)
        preview, _ = submit(page, 'Preview changes')
        expect(page.locator('.processed')).to_be_visible()
        batch, transferred = submit(page, 'Run on 2 images')
        assert len(photo) < transferred < len(photo) + 8192
        expect(page.get_by_role('heading', name='Ready to download')).to_be_visible(timeout=20000)
        capture(page, 'after-workflow')
        page.get_by_role('button', name='Compare image', exact=True).click()
        page.get_by_role('option', name='brick.jpg', exact=True).click()
        expect(page.get_by_role('button', name='Compare image', exact=True)).to_have_text('brick.jpg')
        with page.expect_download() as download:
            page.get_by_role('button', name='Download', exact=True).click()
        with zipfile.ZipFile(download.value.path()) as archive:
            assert len(archive.namelist()) == 4
        new_page = browser.new_page(viewport={'width':850,'height':780})
        new_page.goto(base + '/#queue')
        link = new_page.locator(f'a[href="#queue/{batch["id"]}"]')
        expect(link).to_be_visible()
        assert new_page.locator(f'a[href="#queue/{preview["id"]}"]').count() == 0
        capture(new_page, 'after-queue')
        link.click()
        expect(new_page.get_by_role('heading', name='Ready to download')).to_be_visible()
        page.get_by_role('button', name='Edit images and settings').click()
        assert page.request.delete(base + '/api/batches/' + batch['id']).status == 204
        with page.expect_response(lambda r: r.url == base + '/api/batches' and r.status == 410):
            _, retried = submit(page, 'Run on 2 images')
        assert len(photo) * 2 < retried < len(photo) * 2 + 8192
        expect(page.get_by_role('heading', name='Ready to download')).to_be_visible()
        with page.expect_file_chooser() as chooser:
            page.get_by_role('button', name='Use workflow on new images').click()
        chooser.value.set_files(files[:1])
        expect(page.get_by_role('button', name='Run on 1 image')).to_be_enabled()
        page.goto(base + '/#tools/compress')
        page.reload()
        gif = base64.b64decode('R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==')
        page.locator('input[type=file]').first.set_input_files({'name':'dot.gif','mimeType':'image/gif','buffer':gif})
        capture(page, 'after-compress')
        small, _ = submit(page, 'Compress images')
        expect(page.get_by_text('Original kept', exact=False)).to_be_visible()
        capture(page, 'after-compression-result')
        output = page.request.get(base + '/api/batches/' + small['id']).json()['images'][0]['outputs'][0]
        assert page.request.get(f'{base}/api/batches/{small["id"]}/outputs/{output["id"]}').body() == gif
        print('Passed mixed upload reuse, expired reference recovery, fresh-browser history, comparison, ZIP, workflow reuse and byte-identical compression.')
    finally:
        for job_id in created:
            page.request.delete(base + '/api/batches/' + job_id)
        browser.close()
