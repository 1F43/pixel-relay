// Polls batch status and presents the queue and its downloads.

import { useCallback, useEffect, useState } from 'react';
import { Card, Checkbox, Link, ProgressBar, ToolbarButton } from '@fae-suite/ui/controls';
import { ChevronRightIcon, ClockIcon, ImportIcon, HintMessage } from '@fae-suite/ui/visual';
import { CompactDownload, Thumbnails } from './workspace';
import { ApiError, isRunning, request } from './model';
import type { Batch } from './model';

export function useBatch(id: string, revision = 0) {
  const [data, setData] = useState<Batch>();
  const [error, setError] = useState('');
  const [missingId, setMissingId] = useState('');
  useEffect(() => {
    setError('');
    setMissingId('');
    if (!id) return;
    const controller = new AbortController();
    let timer: number | undefined;
    let retries = 0;
    async function update() {
      try {
        const batch = await request<Batch>(`/api/batches/${id}`, {signal: controller.signal});
        if (controller.signal.aborted) return;
        retries = 0;
        setData(batch);
        if (isRunning(batch)) timer = window.setTimeout(update, 750);
      } catch (reason) {
        if (controller.signal.aborted) return;
        const temporary = reason instanceof TypeError ||
          (reason instanceof ApiError && (reason.status === 429 || reason.status >= 500));
        if (temporary && retries < 3) {
          timer = window.setTimeout(update, 1000 * 2 ** retries++);
          return;
        }
        if (reason instanceof ApiError && reason.status === 404) {
          setMissingId(id);
          setData(undefined);
        }
        setError(reason instanceof Error ? reason.message : 'Unable to load this batch.');
      }
    }
    update();
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [id, revision]);
  return { batch: data?.id === id ? data : undefined, error, missing: Boolean(id) && missingId === id };
}

function BatchLink({ id, checked, onReady, onCheck, onMissing }: {
  id: string; checked: boolean; onReady(id: string): void; onCheck(checked: boolean): void; onMissing(id: string): void;
}) {
  const { batch, error, missing } = useBatch(id);
  const available = !!batch && !isRunning(batch) && batch.images.some(image => image.outputs.length);
  useEffect(() => { if (available) onReady(id); }, [available, id, onReady]);
  useEffect(() => { if (missing) onMissing(id); }, [missing, id, onMissing]);
  if (missing) return null;
  if (error) return <HintMessage tone="error">{error}</HintMessage>;
  if (!batch) return <p className="muted">Loading batch…</p>;
  const {images, createdAt, recipe} = batch;
  const failed = images.filter(item => item.state === 'Failed').length;
  const ready = images.filter(item => item.state === 'Ready').length;
  const date = new Date(createdAt.endsWith('Z') ? createdAt : createdAt + 'Z');
  const edits = [recipe.removeBackground && 'Cutout', recipe.crop !== 'fit' && 'Crop',
    recipe.sizes === 'both' ? 'Web + thumbnail' : recipe.sizes === 'web' ? 'Web' : recipe.sizes === 'custom'
      ? `${recipe.maxEdge} px` : recipe.sizes === 'exact' ? `${recipe.width} × ${recipe.height} px`
        : recipe.sizes === 'thumbnail' && 'Thumbnail', recipe.format === 'webp-lossless' ? 'WebP lossless' : recipe.format === 'png8' ? 'PNG-8' : recipe.format.toUpperCase()].filter(Boolean).join(' · ');
  const name = images[0].originalName;
  return <Card className="workspace-card batch-link">
    <div className="batch-summary">
      <Checkbox checked={checked} disabled={!available} ariaLabel={`Select ${name} batch`} onChange={onCheck} />
      <Thumbnails batch={batch} />
      <div className="batch-title">
        <Link href={`#queue/${id}`} underline="none">{name}{images.length > 1 && ` + ${images.length - 1} more`} <ChevronRightIcon /></Link>
        <small>{date.toLocaleString(undefined, {dateStyle:'medium', timeStyle:'short'})} · {edits}</small>
      </div>
      <div className="batch-status">{isRunning(batch) ? <><span>{ready + failed} of {images.length} processed</span>
        <ProgressBar label="Batch progress" value={ready + failed} max={images.length} effect="shimmer" /></>
        : <span className={failed ? 'state failed' : 'state ready'}>{failed ? `${ready} ready · ${failed} failed` : `${ready} ready`}</span>}</div>
      <CompactDownload batch={batch} disabled={!available} />
    </div>
  </Card>;
}

export function Queue({ history, onMissing }: {history: string[]; onMissing(id: string): void}) {
  const [page, setPage] = useState(0);
  const pageSize = 25;
  const pages = Math.max(1, Math.ceil(history.length / pageSize));
  const currentPage = Math.min(page, pages - 1);
  const visible = history.slice(currentPage * pageSize, (currentPage + 1) * pageSize);
  const [available, setAvailable] = useState<string[]>([]);
  const [selected, setSelected] = useState<string[]>([]);
  const markReady = useCallback((id: string) => setAvailable(current => current.includes(id) ? current : [...current,id]), []);
  const removeMissing = useCallback((id: string) => {
    setAvailable(current => current.filter(item => item !== id));
    setSelected(current => current.filter(item => item !== id));
    onMissing(id);
  }, [onMissing]);
  const readyOnPage = visible.filter(id => available.includes(id));
  const checkedOnPage = readyOnPage.filter(id => selected.includes(id));
  const download = () => {
    const ids = new URLSearchParams();
    for (const id of checkedOnPage) ids.append('id', id);
    location.href = `/api/batches/zip?${ids}`;
  };
  return <>
    <div className="page-heading"><h1>Queue</h1><p>Open a batch to compare images, retry failures, or check when results expire.</p></div>
    {history.length > 0 && <div className="line queue-tools">
      <Checkbox label="Select all ready" checked={readyOnPage.length > 0 && checkedOnPage.length === readyOnPage.length}
        indeterminate={checkedOnPage.length > 0 && checkedOnPage.length < readyOnPage.length} disabled={!readyOnPage.length}
        onChange={all => setSelected(all ? readyOnPage : [])} />
      <ToolbarButton className="primary-button" disabled={!checkedOnPage.length} onClick={download}>
        <ImportIcon />Download ZIP{checkedOnPage.length > 0 && ` (${checkedOnPage.length})`}
      </ToolbarButton>
    </div>}
    <div className="batch-list">{history.length ? visible.map(id => <BatchLink key={id} id={id} checked={selected.includes(id)}
      onReady={markReady} onMissing={removeMissing} onCheck={value => setSelected(current => value ? [...current,id] : current.filter(item => item !== id))} />)
      : <Card className="workspace-card"><div className="empty-queue"><ClockIcon /><h2>No batches yet</h2>
        <p className="muted">Run a tool or workflow to see your results here.</p>
        <Link href="#tools" className="app-toolbar-button quiet-button" underline="none">Choose a tool <ChevronRightIcon /></Link>
      </div></Card>}</div>
    {pages > 1 && <div className="line">
      <ToolbarButton className="quiet-button" disabled={currentPage === 0} onClick={() => setPage(currentPage - 1)}>Previous</ToolbarButton>
      <span>Page {currentPage + 1} of {pages}</span>
      <ToolbarButton className="quiet-button" disabled={currentPage + 1 >= pages} onClick={() => setPage(currentPage + 1)}>Next</ToolbarButton>
    </div>}
  </>;
}
