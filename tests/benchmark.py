# Measures preview and six-image batch latency on an isolated local server.

import argparse
import json
import socket
import statistics
import subprocess
import tempfile
import time
from pathlib import Path

import psutil
import requests

parser = argparse.ArgumentParser()
parser.add_argument('dotnet')
parser.add_argument('dll', type=Path)
parser.add_argument('--reuse', action='store_true')
args = parser.parse_args()
project = Path(__file__).resolve().parents[1]
photo = (project / 'tests/Fixtures/coffee.jpg').read_bytes()
recipe = json.dumps(dict(format='webp', sizes='both', crop='fit', quality=82, removeBackground=False))
(project / '.local').mkdir(exist_ok=True)
for workers in (1, 2):
    with tempfile.TemporaryDirectory(dir=project / '.local') as temp, requests.Session() as http:
        with socket.socket() as port:
            port.bind(('127.0.0.1', 0))
            base = f'http://127.0.0.1:{port.getsockname()[1]}'
        process = subprocess.Popen([args.dotnet, str(args.dll.resolve()), '--urls', base, '--PhotoBatchData', temp,
                                    '--Parallelism', str(workers)], cwd=project / 'api', stdout=subprocess.DEVNULL)
        try:
            for _ in range(150):
                if process.poll() is not None:
                    raise RuntimeError('Benchmark server failed to start')
                try:
                    if http.get(base + '/api/health', timeout=1).ok:
                        break
                except requests.ConnectionError:
                    pass
                time.sleep(.1)
            monitor = psutil.Process(process.pid)
            durations = []
            peak = 0
            for run in range(4):
                start = time.perf_counter()
                reference = None
                transferred = 0
                for count in (1, 6):
                    data = {'recipe':recipe}
                    if count == 1:
                        data['preview'] = 'true'
                    skip = int(reference is not None and args.reuse)
                    if skip:
                        data['sourceIds'] = json.dumps([reference] + [None] * (count - 1))
                    files = [('files', (f'photo-{n}.jpg', photo, 'image/jpeg')) for n in range(skip, count)]
                    transferred += len(photo) * len(files)
                    response = http.post(base + '/api/batches', data=data, files=files, timeout=30)
                    response.raise_for_status()
                    created = response.json()
                    reference = created['images'][0].get('sourceToken', created['images'][0]['id'])
                    while True:
                        peak = max(peak, monitor.memory_info().rss)
                        rows = http.get(base + '/api/batches/' + created['id'], timeout=5).json()['images']
                        if all(row['state'] == 'Ready' for row in rows):
                            break
                        if any(row['state'] == 'Failed' for row in rows) or time.perf_counter() - start > 60:
                            raise RuntimeError('Batch failed or timed out')
                        time.sleep(.025)
                durations.append(time.perf_counter() - start)
            print(f'{workers} workers: {statistics.median(durations[1:]):.3f}s median, {peak / 1048576:.1f} MiB sampled peak, {transferred} source bytes', flush=True)
        finally:
            process.terminate()
            process.wait(timeout=10)
