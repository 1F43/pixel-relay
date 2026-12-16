// Mounts the app and handles tool, workflow, and queue navigation.

import { useCallback, useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { Card, Link, NavigationMenu, ThemeSwitch, ToolbarButton, type ColorTheme } from '@fae-suite/ui/controls';
import { ConfirmationDialog, TextInputDialog } from '@fae-suite/ui/overlays';
import { inspectAnimation, useAnimationInspection } from './animation';
import { CameraIcon, EditIcon, ChevronLeftIcon, ChevronRightIcon, ClockIcon, DocumentIcon, HintMessage, MoveIcon, ResetIcon, ScrollArea, SettingsIcon, WindowIcon } from '@fae-suite/ui/visual';
import '@fae-suite/ui/styles.css';
import './theme.css';
import { Settings } from './settings';
import { Queue, useBatch } from './queue';
import { AddImagesButton, BatchResults, DraftPreview, Sources } from './workspace';
import { ApiError, baseRecipe, fullFrame, hasValidDimensions, isRunning, persist, presets, request, stored, tools } from './model';
import type { Batch, CropBox, MaskStroke, Preset, Recipe, Tool } from './model';

const groups = [{ label: 'Browse tools', links: tools.map(tool => ({
  label: tool.title, href: `#tools/${tool.id}`, description: tool.description
})) }];
const icons = {compress:MoveIcon, resize:WindowIcon, convert:ResetIcon, background:DocumentIcon};
const readRoute = () => location.hash.slice(1).replace(/^\//,'') || 'tools';
const isBatchId = (value?: string): value is string => Boolean(value?.match(/^[a-f0-9-]{36}$/i));
function Header({ route }: {route: string}) {
  const [theme, setTheme] = useState<ColorTheme>(() => stored('photo-batch-theme', 'light'));
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    persist('photo-batch-theme', theme);
  }, [theme]);
  return <header className="site-header"><div className="shell header-row">
    <Link href="#tools" variant="quiet" underline="none" className="brand"><span className="brand-mark"><CameraIcon /></span>Pixel Relay</Link>
    <div className="site-nav">
      <div className="nav-pair">
        <Link href="#tools" className="nav-link" variant="quiet" underline="none" current={route.startsWith('tools') ? 'page' : false}>Tools</Link>
        <div className="tools-menu"><NavigationMenu ariaLabel="Tool shortcuts" groups={groups} align="start" openDelay={175} /></div>
      </div>
      <Link href="#workflows" className="nav-link" variant="quiet" underline="none" current={route === 'workflows' ? 'page' : false}>Workflows</Link>
      <Link href="#queue" className="nav-link" variant="quiet" underline="none" current={route.startsWith('queue') ? 'page' : false}>Queue</Link>
    </div>
    <div className="theme-button"><ThemeSwitch value={theme} onChange={setTheme} /></div>
  </div></header>;
}

function Home() {
  return <>
    <section className="tools-section" aria-labelledby="tools-heading">
      <div className="catalog-heading">
        <div><h1 id="tools-heading">Image tools</h1><p>Prepare images for the web, one file or a batch at a time.</p></div>
      </div>
      <div className="tool-grid">{tools.map(tool => {
        const Icon = icons[tool.id];
        return <Card key={tool.id} className={`tool-card ${tool.id}`} href={`#tools/${tool.id}`} label={tool.title}>
          <div className="tool-art" aria-hidden="true"><span className="art-image" /><span className="art-overlay" /></div>
          <span className="tool-icon"><Icon /></span>
          <div className="line"><h3>{tool.title}</h3><ChevronRightIcon /></div>
          <p>{tool.description}</p>
        </Card>;
      })}</div>
    </section>
    <div className="more-tools">
      <Card className="workflow-cta" href="#workflows" label="Open workflows">
        <span className="tool-icon"><SettingsIcon /></span>
        <div><h2>Workflows</h2><p>Resize, crop and convert together. Save the settings for next time.</p></div>
        <ChevronRightIcon />
      </Card>
      <Card className="workflow-cta" href="#queue" label="Open queue">
        <span className="tool-icon"><ClockIcon /></span>
        <div><h2>Queue</h2><p>Track running batches, retry failed images and download results.</p></div>
        <ChevronRightIcon />
      </Card>
    </div>
  </>;
}

function App() {
  const [route, setRoute] = useState(readRoute);
  const [files, setFiles] = useState<File[]>([]);
  const [regions, setRegions] = useState<Map<File, CropBox>>(new Map());
  const [maskEdits, setMaskEdits] = useState<Map<File, MaskStroke[]>>(new Map());
  const [defaultBox, setDefaultBox] = useState(fullFrame);
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [recipe, setRecipe] = useState<Recipe>(baseRecipe);
  const [presetIndex, setPresetIndex] = useState('0');
  const [saved, setSaved] = useState<Preset[]>(() => stored('photo-batch-presets-v1', []));
  const [history, setHistory] = useState<string[]>(() => stored<string[]>('photo-batch-history-v1', []).filter(isBatchId));
  const [currentId, setCurrentId] = useState('');
  const [previewId, setPreviewId] = useState('');
  const [error, setError] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [saving, setSaving] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState('');
  const [deleting, setDeleting] = useState(false);
  const [animatedReplacement, setAnimatedReplacement] = useState<{batch: string; image: string; file: File}>();
  const [reloading, reload] = useState(0);
  const main = useRef<HTMLElement>(null);
  const viewport = useRef<HTMLDivElement>(null);
  const editorSession = useRef(0);
  const uploadedSources = useRef(new WeakMap<File, string>());
  const [page, path] = route.split('/');
  const queue = page === 'queue';
  const tool: Tool | undefined = page === 'tools' ? tools.find(item => item.id === path) : undefined;
  const workflow = page === 'workflows';
  const batchId = queue ? (isBatchId(path) ? path : '') : tool || workflow ? currentId : '';
  const {batch: shownBatch, error: batchError} = useBatch(batchId, reloading);
  const sourceFile = selectedFile && files.includes(selectedFile) ? selectedFile : files[0];
  const animation = useAnimationInspection(files);
  const animationNotice = animation.pending ? 'Checking images for animation…'
    : animation.animated ? 'Animated images export as a single frame.'
    : animation.unknown ? 'Some images could not be checked. Exports use a single frame.' : undefined;

  useEffect(() => {
    const changed = () => {
      editorSession.current++;
      setRoute(readRoute());
      setCurrentId('');
      setSubmitting(false);
      setError('');
      setDeleteTarget('');
      setAnimatedReplacement(undefined);
      if (viewport.current) viewport.current.scrollTop = 0;
    };
    window.addEventListener('hashchange', changed);
    return () => window.removeEventListener('hashchange', changed);
  }, []);

  useEffect(() => { main.current?.focus({preventScroll:true}); }, [route]);
  useEffect(() => { persist('photo-batch-history-v1', history); }, [history]);
  useEffect(() => {
    if (!queue || batchId) return;
    const controller = new AbortController();
    request<string[]>('/api/batches', {signal:controller.signal}).then(ids => {
      if (!controller.signal.aborted) setHistory(current => [...new Set([...ids, ...current])]);
    }).catch(reason => { if (!controller.signal.aborted) setError(reason.message); });
    return () => controller.abort();
  }, [queue, batchId]);
  const removeFromHistory = useCallback((id: string) => {
    setHistory(recent => recent.filter(item => item !== id));
  }, []);
  useEffect(() => {
    if (!tool) return;
    setDefaultBox(fullFrame);
    setRegions(new Map());
    setRecipe({ ...baseRecipe, ...tool.recipe });
    setPresetIndex('custom');
  }, [tool]);

  function updateFiles(next: File[]) {
    setFiles(next);
    setRegions(previous => new Map([...previous].filter(([file]) => next.includes(file))));
    setMaskEdits(previous => new Map([...previous].filter(([file]) => next.includes(file))));
    setCurrentId('');
    if (selectedFile && !next.includes(selectedFile)) setSelectedFile(null);
  }

  function startOver() {
    setRegions(new Map());
    setDefaultBox(fullFrame);
    setMaskEdits(new Map());
    setError('');
    setPreviewId('');
    edit(tool ? { ...baseRecipe, ...tool.recipe } : baseRecipe, tool ? 'custom' : '0');
  }

  const rejectFiles = () => setError('Some files could not be added. Check the file type, file size and batch limit.');

  async function run(preview = false, edits = maskEdits) {
    if (animation.pending) return;
    const session = editorSession.current;
    const isCurrent = () => session === editorSession.current && readRoute() === route;
    setSubmitting(true);
    setError('');
    const body = new FormData();
    body.set('recipe', JSON.stringify({...recipe, compressionOnly:tool?.id === 'compress'}));
    if (preview) body.set('preview', 'true');
    const inputs = preview && sourceFile ? [sourceFile] : files;
    if (recipe.crop === 'manual')
      body.set('crops', JSON.stringify(inputs.map(file => regions.get(file) ?? defaultBox)));
    if (recipe.removeBackground && inputs.some(file => edits.has(file)))
      body.set('maskEdits', JSON.stringify(inputs.map(file => edits.get(file) ?? [])));
    const tokens = inputs.map(file => uploadedSources.current.get(file) ?? null);
    if (tokens.some(Boolean)) body.set('sourceIds', JSON.stringify(tokens));
    inputs.forEach((file, index) => { if (!tokens[index]) body.append('files', file); });
    try {
      let created: Batch;
      try {
        created = await request<Batch>('/api/batches', {method:'POST', body});
      } catch (reason) {
        if (!(reason instanceof ApiError && reason.status === 410 && tokens.some(Boolean))) throw reason;
        body.delete('sourceIds');
        body.delete('files');
        for (const file of inputs) body.append('files', file);
        created = await request<Batch>('/api/batches', {method:'POST', body});
      }
      created.images.forEach((image, index) => {
        if (image.sourceToken) uploadedSources.current.set(inputs[index], image.sourceToken);
      });
      if (!preview) setHistory(recent => [created.id, ...recent]);
      if (isCurrent()) {
        setCurrentId(created.id);
        setPreviewId(preview ? created.id : '');
      }
    } catch (reason) {
      if (isCurrent()) setError((reason as Error).message);
    }
    finally { if (isCurrent()) setSubmitting(false); }
  }

  async function requeue(imageId: string, file?: File, confirmed = false) {
    if (!shownBatch) return;
    const session = editorSession.current;
    const isCurrent = () => session === editorSession.current && readRoute() === route;
    if (file && !confirmed) {
      const status = await inspectAnimation(file);
      if (!isCurrent()) return;
      if (status !== 'still') {
        setAnimatedReplacement({batch: shownBatch.id, image: imageId, file});
        return;
      }
    }
    setError('');
    const body = file ? new FormData() : undefined;
    if (file) body!.append('file', file);
    try {
      const url = `/api/batches/${shownBatch.id}`;
      await request<void>(`${url}/images/${imageId}/${file ? 'replace' : 'retry'}`, {method:'POST', body});
      if (isCurrent()) reload(value => value + 1);
    } catch (reason) { if (isCurrent()) setError((reason as Error).message); }
  }

  async function deleteBatch(id: string) {
    const session = editorSession.current;
    setDeleteTarget('');
    setDeleting(true);
    setError('');
    try {
      try { await request<void>(`/api/batches/${id}`, {method:'DELETE'}); }
      catch (reason) { if (!(reason instanceof ApiError) || reason.status !== 404) throw reason; }
      removeFromHistory(id);
      if (readRoute() === `queue/${id}`) location.hash = 'queue';
    } catch (reason) {
      if (editorSession.current === session) setError((reason as Error).message);
    } finally { setDeleting(false); }
  }

  function savePreset(name: string) {
    setSaving(false);
    const label = name.trim().slice(0, 48);
    if (!label) return;
    const next = [...saved.filter(preset => preset.name.toLowerCase() !== label.toLowerCase()), {name:label, recipe, cropBox: recipe.crop === 'manual' ? regions.get(sourceFile) ?? defaultBox : undefined}];
    setSaved(next);
    setPresetIndex(String(presets.length + next.length - 1));
    persist('photo-batch-presets-v1', next);
  }

  const allPresets = [...presets, ...saved];
  function edit(next: Recipe, index = 'custom') {
    setRecipe(next);
    setPresetIndex(index);
    setCurrentId('');
  }
  const results = shownBatch ? <BatchResults batch={shownBatch} preview={shownBatch.id === previewId} inQueue={queue}
    onRetry={requeue} onReplace={requeue} maskEdits={sourceFile ? maskEdits.get(sourceFile) : undefined}
    onApplyMask={sourceFile && !queue && shownBatch.id === previewId ? strokes => {
      const next = new Map(maskEdits).set(sourceFile, strokes);
      setMaskEdits(next);
      void run(true, next);
    } : undefined} /> : batchId && !batchError ? <HintMessage>Loading batch…</HintMessage> : null;
  return <div className="app-frame">
    <Header route={route} />
    <ScrollArea viewportRef={viewport} className="page-scroll" viewportClassName="page-viewport">
      <main className="shell main" ref={main} tabIndex={-1}>
        {(error || batchError) && <div role="alert" className="notice"><HintMessage tone="error">{error || batchError}</HintMessage></div>}
        {queue ? batchId ? <>
          <div className="page-heading line">
            <Link href="#queue" className="app-toolbar-button quiet-button" underline="none"><ChevronLeftIcon />All batches</Link>
            {shownBatch && <ToolbarButton className="quiet-button" disabled={deleting || isRunning(shownBatch)}
              onClick={() => setDeleteTarget(shownBatch.id)}>Delete batch</ToolbarButton>}
          </div>
          {results}
        </> : <Queue history={history} onMissing={removeFromHistory} /> : tool || workflow ? <>
          <div className="page-heading">
            <h1>{tool?.title ?? 'Workflows'}</h1>
            <p>{tool?.description ?? 'Combine edits for every image. Preview one, then run the batch or save your settings for later.'}</p>
          </div>
          <div className="editor">
            {batchId && batchId !== previewId && !batchError ? <div className="line">
              <ToolbarButton className="quiet-button" onClick={() => edit(recipe, presetIndex)}><EditIcon />Edit images and settings</ToolbarButton>
              <div className="recipe-actions">
                <ToolbarButton className="quiet-button" onClick={startOver}><ResetIcon />Start over</ToolbarButton>
                <AddImagesButton remaining={20 - files.length} disabled={submitting} onReject={rejectFiles}
                  onAdd={next => updateFiles([...files, ...next])} />
                {workflow && <AddImagesButton remaining={20} label="Use workflow on new images" disabled={submitting} onReject={rejectFiles}
                  onAdd={next => {
                    setDefaultBox(regions.get(sourceFile) ?? defaultBox);
                    updateFiles([...next]);
                  }} />}
              </div>
            </div> : <Card className="workspace-card edit-card">
              <Sources files={files} selected={sourceFile} onSelect={file => {
                setSelectedFile(file);
                if (previewId === currentId) setCurrentId('');
              }} disabled={submitting} onChange={updateFiles} onReject={rejectFiles} animationNotice={animationNotice} />
              <Settings file={sourceFile} box={regions.get(sourceFile) ?? defaultBox}
                onCrop={(box, all) => {
                  if (all) { setDefaultBox(box); setRegions(new Map()); }
                  else setRegions(previous => new Map(previous).set(sourceFile, box));
                  edit(recipe);
                }}
                recipe={recipe} tool={tool} presets={allPresets} presetIndex={presetIndex} disabled={submitting || animation.pending}
                onChange={edit} onPreset={index => {
                  const preset = allPresets[Number(index)];
                  if (preset) { setRegions(new Map()); setDefaultBox(preset.cropBox ?? fullFrame); }
                  edit(preset?.recipe ?? recipe, index);
                }}
                onSave={() => setSaving(true)} onCombine={() => { setCurrentId(''); location.hash = 'workflows'; }}
                onRun={() => run()} onPreview={() => run(true)}
                count={files.length} canRun={Boolean(files.length) && hasValidDimensions(recipe) && !submitting && !animation.pending} />
            </Card>}
            {results ?? (sourceFile && recipe.crop !== 'manual' && <DraftPreview file={sourceFile} />)}
          </div>
        </> : <Home />}
        {saving && <TextInputDialog title="Save workflow" message={recipe.crop === 'manual' ? 'The selected image’s crop will apply to new images in this preset.' : 'Choose it again from Presets in this browser.'} inputLabel="Workflow name"
          confirmText="Save" placeholder="e.g. Editorial images" onConfirm={savePreset} onCancel={() => setSaving(false)} />}
        {deleteTarget && <ConfirmationDialog title="Delete this batch?" type="danger" confirmText="Delete batch" showCancel
          message="This permanently deletes the copies of the original images and all exports stored for this batch."
          onCancel={() => setDeleteTarget('')} onConfirm={() => void deleteBatch(deleteTarget)} />}
        {animatedReplacement && <ConfirmationDialog title="Replace image?" type="warning" confirmText="Replace image" showCancel
          message="This replacement exports as a single frame."
          onCancel={() => setAnimatedReplacement(undefined)} onConfirm={() => {
            const {batch, image, file} = animatedReplacement;
            setAnimatedReplacement(undefined);
            if (shownBatch?.id === batch) void requeue(image, file, true);
          }} />}
      </main>
    </ScrollArea>
  </div>;
}

createRoot(document.getElementById('root')!).render(<App />);
