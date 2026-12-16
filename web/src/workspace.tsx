// Renders file selection, previews, and processing results.

import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { AddIcon, Card, ComboBox, DropZone, FilePicker, FilterChips, Image, ImageComparison, Link, ProgressBar, SurfaceIconButton, ToolbarButton, ExpandToggleButton, VisibilityIcon } from '@fae-suite/ui/controls';
import { Tooltip } from '@fae-suite/ui/overlays';
import { CloseIcon, ImportIcon, ClockIcon, EditIcon, ResetIcon, ScrollArea } from '@fae-suite/ui/visual';
import type { Batch, BatchImage, MaskStroke } from './model';
import { bytesLabel, downloadUrl, isRunning, originalUrl, outputUrl, outputViewUrl, previewUrl } from './model';
import { MaskEditor } from './mask-editor';

import { useImage } from './crop';

const accept = '.jpg,.jpeg,.jfif,.png,.webp,.avif,.gif,.bmp,.heic,.heif,.tif,.tiff,.jxl,.jp2,.psd,.ico,.qoi,.tga';
const maximumBytes = 15 * 1024 * 1024;

function SourceFile({ file, selected, disabled, onSelect, onRemove }: {
  file: File; selected: boolean; disabled: boolean; onSelect(): void; onRemove(): void;
}) {
  const url = useImage(file);
  return <li>
    <ToolbarButton className="source-select" aria-label={file.name} pressed={selected} disabled={disabled} onClick={onSelect}>
      {url && <Image src={url} preview={false} className="queue-thumb" alt="" />}
      <span>{file.name}</span>
    </ToolbarButton>
    <Tooltip content={`Remove ${file.name}`}><SurfaceIconButton label={`Remove ${file.name}`} disabled={disabled} onClick={onRemove}><CloseIcon /></SurfaceIconButton></Tooltip>
  </li>;
}

export function AddImagesButton({ remaining, disabled, onAdd, onReject, label = 'Add more images' }: {
  remaining: number; disabled: boolean; onAdd(files: readonly File[]): void; onReject(): void; label?: string;
}) {
  const picker = useRef<HTMLSpanElement>(null);
  const blocked = disabled || remaining < 1;
  return <>
    <ToolbarButton className="quiet-button" disabled={blocked} onClick={() => picker.current?.querySelector('button')?.click()}>
      <AddIcon />{label}
    </ToolbarButton>
    <span hidden ref={picker}>
      <FilePicker ariaLabel={label} accept={accept} selectionMode="multiple"
        maxFiles={Math.max(0, remaining)} maxFileSize={maximumBytes} disabled={blocked} onReject={onReject} onFilesChange={onAdd} />
    </span>
  </>;
}

export function Sources({ files, selected, onSelect, disabled, onChange, onReject, animationNotice }: {
  files: File[]; selected?: File; onSelect(file: File): void;
  disabled: boolean; onChange(files: File[]): void; onReject(): void;
  animationNotice?: string;
}) {
  const rows = files.length > 0 && <ul className="source-files">{files.map((file, index) =>
    <SourceFile key={index} file={file} selected={file === selected} disabled={disabled} onSelect={() => onSelect(file)}
      onRemove={() => onChange(files.filter((_, position) => position !== index))} />)}</ul>;
  return <div className={files.length ? 'upload populated' : 'upload'}>
    {files.length > 0 && <div className="line">
      <h2>Images ({files.length}/20)</h2>
      <ToolbarButton className="quiet-button" onClick={() => onChange([])} disabled={disabled}><CloseIcon />Clear all</ToolbarButton>
    </div>}
    <DropZone ariaLabel="Add images" buttonLabel={files.length ? 'Browse' : 'Choose images'}
      emptyLabel={files.length >= 20 ? 'Batch full' : files.length ? 'Drop more images here' : 'Drop images here'}
      description={files.length ? undefined : 'Up to 20 images · 15 MB each'} compact={files.length > 0} accept={accept}
      selectionMode="multiple" maxFiles={Math.max(0, 20 - files.length)} maxFileSize={maximumBytes}
      disabled={disabled || files.length >= 20} onReject={onReject} onFilesChange={next => onChange([...files, ...next])} />
    {animationNotice && <p className="frame-note muted" role="status">{animationNotice}</p>}
    {files.length > 3 ? <ScrollArea autoSize className="source-scroll">{rows}</ScrollArea> : rows}
  </div>;
}

export function DraftPreview({ file }: { file: File }) {
  const url = useImage(file);
  return <Card className="workspace-card preview-card">
    <div className="line preview-label"><h2>Original</h2><span className="muted">{file.name} · {bytesLabel(file.size)}</span></div>
    <div className="preview-stage">{url === '' && <p className="muted">Preview unavailable. Check the image or try another file.</p>}{url && <Image src={url} alt={file.name} className="draft-image" cover={false} />}</div>
  </Card>;
}

export function CompactDownload({batch, disabled}: {batch: Batch; disabled: boolean}) {
  const archive = batch.images.length > 1 || batch.images[0]?.outputs.length > 1;
  const description = archive ? 'Download ZIP' : 'Download image';
  return <Tooltip content={description} disabled={disabled}>
    <SurfaceIconButton className="compact-download" disabled={disabled}
      label={`${description} · ${batch.images[0]?.originalName}`} onClick={() => { location.href = downloadUrl(batch); }}>
      <ImportIcon />
    </SurfaceIconButton>
  </Tooltip>;
}

type QueueFilter = 'all' | 'ready' | 'failed';

export function BatchResults({ batch, inQueue, preview = false, onRetry, onReplace, maskEdits, onApplyMask }: {
  batch: Batch; inQueue: boolean; preview?: boolean; onRetry(image: string): void; onReplace(image: string, file: File): void;
  maskEdits?: MaskStroke[]; onApplyMask?(strokes: MaskStroke[]): void;
}) {
  const [folded, setFolded] = useState(false);
  const [filter, setFilter] = useState<QueueFilter>('all');
  const [selectedId, select] = useState('');
  const [selectedOutput, setOutput] = useState('');
  const [replacement, setReplacement] = useState<string | null>(null);
  const [editingMask, setEditingMask] = useState(false);
  const comparisonControls = useRef<HTMLDivElement>(null);
  useEffect(() => { setFolded(false); setFilter('all'); select(''); setOutput(''); setReplacement(null); setEditingMask(false); }, [batch.id]);
  const ready = batch.images.filter(image => image.state === 'Ready');
  const failed = batch.images.filter(image => image.state === 'Failed');
  const visible = filter === 'ready' ? ready : filter === 'failed' ? failed : batch.images;
  const selected = ready.find(image => image.id === selectedId) ?? ready[0];
  const output = selected?.outputs.find(item => item.id === selectedOutput) ?? selected?.outputs[0];
  const brushOutput = selected?.outputs.find(item => item.hasMaskPreview);
  const running = isRunning(batch);
  const single = batch.images.length === 1 && ready[0]?.outputs.length === 1;
  const download = downloadUrl(batch);
  const sourceBytes = ready.reduce((sum, item) => sum + item.sourceBytes, 0);
  const totalBytes = ready.flatMap(item => item.outputs).reduce((sum, item) => sum + item.bytes, 0);
  const saving = sourceBytes ? Math.round((1 - totalBytes / sourceBytes) * 100) : 0;
  const showRows = (!preview && batch.images.length > 1) || failed.length > 0;
  const original = selected ? originalUrl(batch.id, selected.id) : '';
  function compareImage(id: string) {
    select(id);
    setOutput('');
  }
  return <Card className="workspace-card"><div className="results">
    <div className="line">
      <div className="result-status" aria-live="polite">
        <ExpandToggleButton aria-label={folded ? 'Show results' : 'Collapse results'} open={!folded} onClick={() => setFolded(!folded)} />
        {folded && <Thumbnails batch={batch} />}
        <h2>{preview ? 'Preview' : running ? 'Processing' : failed.length ? 'Needs attention' : 'Ready to download'}</h2>
        {(!preview || running || failed.length > 0) && <span className="muted">{ready.length} of {batch.images.length} ready{failed.length ? ` · ${failed.length} failed` : ''}</span>}
        {!running && ready.length > 0 && <span className="muted">
          {bytesLabel(sourceBytes)} → {bytesLabel(totalBytes)}{saving !== 0 && ` · ${Math.abs(saving)}% ${saving > 0 ? 'smaller' : 'larger'}`}{!single && ' · ZIP'}
        </span>}
      </div>
      <div className="recipe-actions">
        {!preview && !inQueue && <Link href="#queue" className="app-toolbar-button quiet-button" underline="none"><ClockIcon />View queue</Link>}
        {folded ? <CompactDownload batch={batch} disabled={!ready.length} /> :
        <ToolbarButton className="primary-button" disabled={!ready.length} onClick={() => { window.location.href = download; }}>
          <ImportIcon />{running && ready.length ? 'Download ready files' : 'Download'}
        </ToolbarButton>}
      </div>
    </div>
    <ProgressBar label="Batch progress" value={ready.length + failed.length} max={batch.images.length} effect={running ? 'shimmer' : 'plain'} tone={failed.length ? 'warning' : running ? 'accent' : 'success'} />
    {batch.expiresAtUtc && !folded && <div className="muted">Expires <time dateTime={batch.expiresAtUtc}>
      {new Date(batch.expiresAtUtc).toLocaleString(undefined, {dateStyle:'medium', timeStyle:'short'})}
    </time></div>}
    {!folded && <div className={showRows && output ? 'result-grid with-list' : 'result-grid'}>
      {selected && output && <div className="processed" style={{'--output-ratio': output.width / output.height} as CSSProperties}>
        <div className="line" ref={comparisonControls}>
          {ready.length > 1 ? <ComboBox ariaLabel="Compare image" showSearch={false} value={selected.id}
            options={ready.map(image => ({value:image.id,label:image.originalName}))} onChange={compareImage} />
            : <strong>{selected.originalName}</strong>}
          {selected.outputs.length > 1 && <ComboBox ariaLabel="Preview output" showSearch={false} options={selected.outputs.map(item => ({value:item.id,label:`${item.width} × ${item.height}`}))} value={output.id} onChange={setOutput} />}
        </div>
        <ImageComparison key={output.id} framed={false} elevation="flat" aspectRatio={`${output.width} / ${output.height}`} fit="contain" ariaLabel="Compare original and processed image"
          before={{src:output.hasAlignedSource ? outputViewUrl(batch.id, output.id, 'aligned-source') : original, alt:'Original image'}}
          after={{src:previewUrl(batch.id,output.id),alt:'Processed image'}} beforeLabel="Original" afterLabel="Processed" className="comparison" />
        <div className="line muted">
          <span>Original · {bytesLabel(selected.sourceBytes)}</span>
          <span>{output.fileName.split('/').at(-1)} · {output.width} × {output.height} · {bytesLabel(output.bytes)}{output.keptOriginal && ' · Original kept'}</span>
        </div>
        {(output.hasAlignedSource || (brushOutput && onApplyMask)) && <div className="line">
          {output.hasAlignedSource && <Link href={original} target="_blank" className="app-toolbar-button quiet-button" underline="none">View full original</Link>}
          {brushOutput && onApplyMask && <ToolbarButton className="quiet-button" onClick={() => setEditingMask(true)}><EditIcon />Refine cutout</ToolbarButton>}
        </div>}
      </div>}
      {showRows && <div className="result-files">
        {failed.length > 0 && batch.images.length > 1 && <FilterChips<QueueFilter> ariaLabel="Filter images" value={filter} onChange={setFilter} options={[
          {value:'all',label:`All ${batch.images.length}`},{value:'ready',label:`Ready ${ready.length}`},{value:'failed',label:`Failed ${failed.length}`}
        ]} />}
        {visible.length === 0 ? <p className="muted">No images in this view.</p> : <ul className="queue-rows">{visible.map(image =>
          <li key={image.id}>
            <QueueRow batchId={batch.id} image={image} selected={image.id === selected?.id} onSelect={() => {
              compareImage(image.id);
              comparisonControls.current?.scrollIntoView({block:'nearest'});
            }}
              onRetry={() => { setFilter('all'); onRetry(image.id); }} onChoose={() => setReplacement(image.id)} />
            {replacement === image.id && image.state === 'Failed' && <FilePicker ariaLabel={`Choose replacement for ${image.originalName}`}
              buttonLabel="Choose replacement" emptyLabel="Select a new image" accept={accept} maxFileSize={maximumBytes}
              onSelect={file => { setReplacement(null); setFilter('all'); onReplace(image.id, file); }} />}
          </li>)}</ul>}
      </div>}
    </div>}
    {editingMask && brushOutput && onApplyMask && <MaskEditor
      sourceUrl={outputViewUrl(batch.id, brushOutput.id, 'mask-source')}
      previewUrl={outputViewUrl(batch.id, brushOutput.id, 'mask-preview')}
      previous={maskEdits ?? []} onClose={() => setEditingMask(false)}
      onApply={strokes => { setEditingMask(false); onApplyMask(strokes); }} />}
  </div></Card>;
}

export function Thumbnails({batch}: {batch: Batch}) {
  return <span className="thumbnails">{batch.images.filter(image => image.state !== 'Failed').slice(0, 3).map(image => {
    const output = image.outputs[0];
    const src = output ? outputUrl(batch.id, output.id) + '?thumb=true' : originalUrl(batch.id,image.id);
    return <Image key={image.id} src={src} preview={false} loading="lazy" alt="" className="queue-thumb" />;
  })}</span>;
}

function QueueRow({ batchId, image, selected, onSelect, onRetry, onChoose }: {
  batchId: string; image: BatchImage; selected: boolean; onSelect(): void; onRetry(): void; onChoose(): void;
}) {
  return <div className="queue-row">
    {image.state === 'Ready' && <Image src={outputUrl(batchId, image.outputs[0].id) + '?thumb=true'} alt="" preview={false} className="queue-thumb" />}
    <div className="row-file">
      <strong>{image.originalName}</strong>
      {image.error && <small className="error-text">{image.error}</small>}
      {image.outputs.length > 0 && <small className="muted">
        {bytesLabel(image.sourceBytes)} → {bytesLabel(image.outputs.reduce((total, output) => total + output.bytes, 0))}
        {' · '}{image.outputs.map(output => `${output.width} × ${output.height}`).join(' + ')}
      </small>}
    </div>
    <span className={`state ${image.state.toLowerCase()}`}>{image.state}</span>
    {image.state === 'Ready' && <Tooltip content="Compare"><ToolbarButton pressed={selected} aria-label={`Preview ${image.originalName}`} onClick={onSelect}><VisibilityIcon /></ToolbarButton></Tooltip>}
    {image.state === 'Failed' && <div className="row-actions">
      <ToolbarButton className="quiet-button" aria-label={`Retry ${image.originalName}`} onClick={onRetry}><ResetIcon />Retry</ToolbarButton>
      <ToolbarButton className="quiet-button" aria-label={`Replace ${image.originalName}`} onClick={onChoose}><EditIcon />Replace file</ToolbarButton>
    </div>}
  </div>;
}
