// Lets users restore or erase parts of a cutout before export.

import { useEffect, useRef, useState, type PointerEvent } from 'react';
import { ComboBox, NumberInput, ToolbarButton } from '@fae-suite/ui/controls';
import { Dialog } from '@fae-suite/ui/overlays';
import type { MaskPoint, MaskStroke } from './model';

const modes = [{value:'restore', label:'Restore'}, {value:'erase', label:'Erase'}];
const clamp = (value: number) => Math.max(0, Math.min(1, value));

function drawSegment(context: CanvasRenderingContext2D, source: HTMLImageElement, stroke: MaskStroke,
  from: MaskPoint, to: MaskPoint) {
  const {width, height} = context.canvas;
  const radius = stroke.radius * Math.min(width, height);
  const x = from.x * width;
  const y = from.y * height;
  const endX = to.x * width;
  const endY = to.y * height;
  context.save();
  context.globalCompositeOperation = 'destination-out';
  context.lineWidth = radius * 2;
  context.lineCap = 'round';
  context.beginPath();
  if (x === endX && y === endY) {
    context.arc(x, y, radius, 0, Math.PI * 2);
    context.fill();
  } else {
    context.moveTo(x, y);
    context.lineTo(endX, endY);
    context.stroke();
  }
  context.restore();
  if (stroke.mode === 'erase') return;

  const angle = Math.atan2(endY - y, endX - x);
  const shape = new Path2D();
  shape.arc(x, y, radius, angle + Math.PI / 2, angle + 3 * Math.PI / 2);
  shape.arc(endX, endY, radius, angle - Math.PI / 2, angle + Math.PI / 2);
  shape.closePath();
  context.save();
  context.clip(shape);
  context.clearRect(0, 0, width, height);
  context.drawImage(source, 0, 0, width, height);
  context.restore();
}

export function MaskEditor({ sourceUrl, previewUrl, previous, onClose, onApply }: {
  sourceUrl: string; previewUrl: string; previous: MaskStroke[];
  onClose(): void; onApply(strokes: MaskStroke[]): void;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const assets = useRef<{source: HTMLImageElement; preview: HTMLImageElement} | null>(null);
  const active = useRef<MaskStroke | null>(null);
  const [strokes, setStrokes] = useState<MaskStroke[]>([]);
  const [mode, setMode] = useState<MaskStroke['mode']>('restore');
  const [radius, setRadius] = useState(2);
  const [loaded, setLoaded] = useState(false);
  const [error, setError] = useState(false);
  const [showSource, setShowSource] = useState(false);
  const [cursor, setCursor] = useState<MaskPoint>({x:.5, y:.5});
  const totalPoints = [...previous, ...strokes].reduce((count, stroke) => count + stroke.points.length, 0);
  const canPaint = loaded && !showSource && previous.length + strokes.length < 32 && totalPoints < 512;

  useEffect(() => {
    let current = true;
    const source = new Image();
    const preview = new Image();
    source.src = sourceUrl;
    preview.src = previewUrl;
    Promise.all([source.decode(), preview.decode()]).then(() => {
      if (!current || !canvas.current) return;
      const scale = Math.min(1, Math.max(100, window.innerWidth - 110) / source.naturalWidth,
        520 / source.naturalWidth, 420 / source.naturalHeight);
      canvas.current.width = Math.max(1, Math.round(source.naturalWidth * scale));
      canvas.current.height = Math.max(1, Math.round(source.naturalHeight * scale));
      assets.current = {source, preview};
      setLoaded(true);
    }).catch(() => { if (current) setError(true); });
    return () => { current = false; };
  }, [sourceUrl, previewUrl]);

  useEffect(() => {
    const context = canvas.current?.getContext('2d');
    const images = assets.current;
    if (!loaded || !context || !images) return;
    const {width, height} = context.canvas;
    context.clearRect(0, 0, width, height);
    context.drawImage(showSource ? images.source : images.preview, 0, 0, width, height);
    if (showSource) return;
    for (const stroke of strokes) {
      let from = stroke.points[0];
      for (const point of stroke.points) {
        drawSegment(context, images.source, stroke, from, point);
        from = point;
      }
    }
  }, [loaded, showSource, strokes]);

  function point(event: PointerEvent<HTMLCanvasElement>): MaskPoint {
    const box = event.currentTarget.getBoundingClientRect();
    return {x:clamp((event.clientX - box.left) / box.width), y:clamp((event.clientY - box.top) / box.height)};
  }

  function draw(event: PointerEvent<HTMLCanvasElement>) {
    const stroke = active.current;
    const source = assets.current?.source;
    const context = event.currentTarget.getContext('2d');
    if (!stroke || !source || !context || !event.currentTarget.hasPointerCapture(event.pointerId)) return;
    const next = point(event);
    const from = stroke.points.at(-1);
    if (from && Math.hypot(next.x - from.x, next.y - from.y) < .003) return;
    if (stroke.points.length >= Math.min(128, 512 - totalPoints)) return;
    stroke.points.push(next);
    drawSegment(context, source, stroke, from ?? next, next);
  }

  return <Dialog title="Refine cutout" onClose={onClose}>
    {error ? <p role="alert">The cutout preview could not be loaded.</p> : <>
      {!loaded && <p role="status">Loading cutout…</p>}
      <div className="line">
        <div className="recipe-actions">
          <ComboBox ariaLabel="Brush mode" showSearch={false} options={modes} value={mode}
            onChange={value => setMode(value as MaskStroke['mode'])} />
          <div className="limit-setting">
            <NumberInput ariaLabel="Brush radius" min={1} max={10} unit="%" value={radius}
              onChange={value => setRadius(Math.min(10, Math.max(1, Math.round(value))))} />
          </div>
        </div>
        <ToolbarButton className="quiet-button" pressed={showSource} disabled={!loaded} onClick={() => setShowSource(value => !value)}>Show original</ToolbarButton>
      </div>
      <canvas ref={canvas} hidden={!loaded} tabIndex={0} aria-label="Cutout brush canvas"
        style={{touchAction:'none'}}
        onPointerDown={event => {
          if (!canPaint || active.current || !event.isPrimary || event.button !== 0) return;
          active.current = {mode, radius:radius / 100, points:[]};
          event.currentTarget.setPointerCapture(event.pointerId);
          draw(event);
        }}
        onPointerMove={draw}
        onPointerUp={event => {
          draw(event);
          const stroke = active.current;
          active.current = null;
          if (stroke?.points.length) setStrokes(items => [...items, stroke]);
        }}
        onLostPointerCapture={() => {
          const stroke = active.current;
          active.current = null;
          if (stroke?.points.length) setStrokes(items => [...items, stroke]);
        }}
        onKeyDown={event => {
          const direction: Record<string, [number, number]> = {ArrowLeft:[-1,0], ArrowRight:[1,0], ArrowUp:[0,-1], ArrowDown:[0,1]};
          const delta = direction[event.key];
          if (delta) {
            event.preventDefault();
            const step = event.shiftKey ? .05 : .01;
            setCursor({x:clamp(cursor.x + delta[0] * step), y:clamp(cursor.y + delta[1] * step)});
          } else if (event.key === ' ' && canPaint) {
            event.preventDefault();
            setStrokes(items => [...items, {mode, radius:radius / 100, points:[cursor]}]);
          }
        }}
      />
      <p className="muted" aria-live="polite">
        {canPaint ? `Paint on the cutout. Use arrow keys to move the brush and Space to paint at ${Math.round(cursor.x * 100)}%, ${Math.round(cursor.y * 100)}%.`
          : loaded && !showSource ? 'Brush limit reached. Undo a stroke to continue.' : ''}
      </p>
      <div className="line">
        <ToolbarButton className="quiet-button" disabled={!strokes.length} onClick={() => setStrokes(items => items.slice(0, -1))}>Undo stroke</ToolbarButton>
        {previous.length > 0 && <ToolbarButton className="quiet-button" onClick={() => onApply([])}>Clear applied corrections</ToolbarButton>}
        <ToolbarButton className="primary-button" disabled={!strokes.length} onClick={() => onApply([...previous, ...strokes])}>Apply corrections</ToolbarButton>
      </div>
    </>}
  </Dialog>;
}
