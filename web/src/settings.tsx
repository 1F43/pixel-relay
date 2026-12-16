// Renders editing options and updates the current recipe.

import { Checkbox, ComboBox, ImageCropper, NumberInput, Slider, SquareAddButton, ToolbarButton, ToggleSwitch, VisibilityIcon } from '@fae-suite/ui/controls';
import { PlayIcon, SettingsIcon } from '@fae-suite/ui/visual';
import { Tooltip } from '@fae-suite/ui/overlays';
import { dimensionsLabel, exportDimensions, useCropSource } from './crop';
import { hasValidDimensions } from './model';
import type { CropBox, Format, Preset, Recipe, Sizes, Tool } from './model';

const sizes = [
  {value:'original',label:'Keep pixel dimensions'}, {value:'custom',label:'Set a pixel limit'},
  {value:'web',label:'Web · max 1,600 px'}, {value:'thumbnail',label:'Thumbnail · max 400 px'},
  {value:'both',label:'Web + thumbnail'}
];
const formats = [
  {value:'webp',label:'WebP'}, {value:'jpeg',label:'JPEG'}, {value:'png',label:'PNG'},
  {value:'avif',label:'AVIF'}, {value:'jxl',label:'JPEG XL'}, {value:'jp2',label:'JPEG 2000'},
  {value:'webp-lossless',label:'WebP · lossless'}, {value:'png8',label:'PNG-8 · indexed'},
  {value:'gif',label:'GIF'}, {value:'tiff',label:'TIFF'}, {value:'ico',label:'ICO · icon'},
  {value:'bmp',label:'BMP'}, {value:'psd',label:'PSD · flat'}, {value:'qoi',label:'QOI'}, {value:'tga',label:'TGA'}
];
const exactSize = {value:'exact',label:'Exact width × height'};
const frameFits = [{value:'fill',label:'Fill and crop'}, {value:'pad',label:'Fit and pad'}];
const backgroundModes = [{value:'subject',label:'Detect subject'}, {value:'plain',label:'Plain backdrop'}];
const matteColors = [{value:'white',label:'White'}, {value:'black',label:'Black'}];
const compressionFormats = new Set(['webp','jpeg','png','avif','jxl','jp2','webp-lossless','png8','gif','tiff']);
const crops = [
  {value:'fit',label:'No crop'}, {value:'manual',label:'Crop by hand'},
  {value:'square',label:'Auto · Square 1:1'}, {value:'portrait',label:'Auto · Portrait 4:5'}, {value:'wide',label:'Auto · Wide 16:9'}
];
const transparent = (format: string) => !['jpeg','bmp'].includes(format);
const canLimit = (format: string) => format === 'auto' || format === 'jpeg' || format === 'webp';

function Field({label, children}: {label: string; children: React.ReactNode}) {
  return <div className="setting"><span>{label}</span>{children}</div>;
}

export function Settings({ recipe, tool, presets, presetIndex, disabled, onChange, onPreset, onSave, onCombine,
  onRun, onPreview, canRun, count, file, box, onCrop }: {
  recipe: Recipe; tool?: Tool; presets: Preset[]; presetIndex: string; disabled: boolean;
  onChange(recipe: Recipe): void; onPreset(index: string): void; onSave(): void; onCombine(): void;
  onRun(): void; onPreview(): void; canRun: boolean; count: number; file?: File; box: CropBox;
  onCrop(box: CropBox, all?: boolean): void;
}) {
  const resize = !tool || tool.id === 'resize';
  const compress = tool?.id === 'compress';
  const limit = canLimit(recipe.format);
  const quality = limit || ['avif','jxl','jp2'].includes(recipe.format);
  const showSize = resize || compress;
  const exact = recipe.sizes === 'exact';
  const validDimensions = hasValidDimensions(recipe);
  const subject = recipe.backgroundMode === 'subject';
  const sizeLabel = resize ? 'Resize after crop' : 'Pixel dimensions';
  const source = useCropSource(showSize ? file : undefined);
  const outputs = source.size && exportDimensions(source.size, recipe, box);
  const update = (change: Partial<Recipe>) => onChange({...recipe, ...change});
  const allowed = formats.filter(({value}) => (!recipe.removeBackground || transparent(value)) &&
    (!compress || compressionFormats.has(value)));
  if (compress || recipe.format === 'auto') allowed.unshift({value:'auto', label:'WebP or smaller original'});
  const sizeChoices = tool ? sizes.slice(0, 4) : sizes;
  const changeFormat = (value: string) => update({
    format: value as Format,
    sizes: value === 'ico' && exact ? 'original' : recipe.sizes,
    targetKB: canLimit(value) ? recipe.targetKB : undefined,
    resizeToTarget: canLimit(value) && recipe.resizeToTarget,
  });
  const hint = recipe.format === 'auto' ? 'Keeps the original file and its metadata when it already fits a size limit or re-encoding saves no space, unless edits require a new image.'
    : recipe.format === 'gif' ? 'GIF uses up to 256 colors and a single frame.'
    : recipe.format === 'ico' ? 'One icon per image, up to 256 px on the longest edge.'
    : recipe.format === 'png8' ? 'Up to 256 colors. Best for flat graphics with simple transparency.'
    : recipe.format === 'webp-lossless' ? 'Preserves details and transparency. File size depends on the image.'
    : recipe.format === 'psd' ? 'Exports one flattened Photoshop image.'
    : recipe.format === 'qoi' ? 'Fast lossless encoding for graphics and textures.'
    : recipe.format === 'tga' ? 'Targa image for graphics and game textures.'
    : recipe.format === 'bmp' ? 'Uncompressed bitmap. Uses your chosen fill for transparent areas.'
    : recipe.format === 'png' ? 'PNG keeps fine details and transparency without losing quality.'
    : recipe.format === 'tiff' ? 'Lossless TIFF for editing and print. Files may be large.' : '';
  return <div className="settings">
    {!tool && <div className="line">
      <div className="preset"><SettingsIcon /><h2>Presets</h2>
        <ComboBox ariaLabel="Workflow preset" options={[{value:'custom',label:'Custom workflow'}, ...presets.map((preset, index) => ({value:String(index),label:preset.name}))]}
          value={presetIndex} disabled={disabled} onChange={onPreset} />
      </div>
      <ToolbarButton className="quiet-button" disabled={disabled} onClick={onSave}>Save workflow</ToolbarButton>
    </div>}
    {tool && <div className="option-heading">
      <div className="preset"><SettingsIcon /><h2>Settings</h2>
        <Tooltip content="Add another edit in Workflows"><SquareAddButton aria-label="Add another edit" disabled={disabled} onClick={onCombine} /></Tooltip>
      </div>
      {file && <ToolbarButton className="quiet-button" disabled={disabled || !validDimensions} onClick={onPreview}><VisibilityIcon />{compress ? 'Preview file size' : 'Preview changes'}</ToolbarButton>}
    </div>}
    <div className="options">
      {!tool && <Field label="Remove background"><div className="remove-toggle">
        <ToggleSwitch label="Remove background" checked={recipe.removeBackground} disabled={disabled}
          onChange={removeBackground => {
            const format = removeBackground && !transparent(recipe.format) ? 'png' : recipe.format;
            update({removeBackground, format, backgroundMode:recipe.backgroundMode ?? 'subject',
              targetKB:canLimit(format) ? recipe.targetKB : undefined, resizeToTarget:canLimit(format) && recipe.resizeToTarget});
          }} />
        <span>{recipe.removeBackground ? 'On' : 'Off'}</span>
      </div></Field>}
      {recipe.removeBackground && <Field label="Removal method">
        <ComboBox ariaLabel="Removal method" showSearch={false} options={backgroundModes}
          value={recipe.backgroundMode ?? 'plain'} disabled={disabled}
          onChange={backgroundMode => update({backgroundMode:backgroundMode as Recipe['backgroundMode']})} />
      </Field>}
      {resize && <Field label="Crop"><ComboBox ariaLabel="Crop" showSearch={false} options={crops} value={recipe.crop}
        disabled={disabled} onChange={value => update({crop:value as Recipe['crop']})} /></Field>}
      {showSize && <Field label={sizeLabel}><ComboBox ariaLabel={sizeLabel} showSearch={false}
        options={recipe.format === 'ico' || compress ? sizeChoices : [...sizeChoices,exactSize]}
        value={recipe.sizes} disabled={disabled} onChange={value => update({
          sizes:value as Sizes, maxEdge:recipe.maxEdge ?? 1200, width:recipe.width ?? 1080, height:recipe.height ?? 1080,
          resizeToTarget:value !== 'exact' && recipe.resizeToTarget,
        })} /></Field>}
      {showSize && recipe.sizes === 'custom' && <Field label="Max width or height"><NumberInput ariaLabel="Maximum width or height" min={1} max={12000} unit="px" step={1}
        value={recipe.maxEdge ?? 1200} disabled={disabled} onChange={maxEdge => update({maxEdge})} /></Field>}
      {showSize && exact && <>
        <Field label="Image fit"><ComboBox ariaLabel="Image fit" showSearch={false} options={frameFits}
          value={recipe.frameFit ?? 'fill'} disabled={disabled}
          onChange={frameFit => update({frameFit:frameFit as Recipe['frameFit']})} /></Field>
        <Field label="Output width"><NumberInput ariaLabel="Output width" min={1} max={12000} unit="px" step={1}
          value={recipe.width ?? 1080} disabled={disabled} onChange={width => update({width})} /></Field>
        <Field label="Output height"><NumberInput ariaLabel="Output height" min={1} max={12000} unit="px" step={1}
          value={recipe.height ?? 1080} disabled={disabled} onChange={height => update({height})} /></Field>
      </>}
      <Field label="Format"><ComboBox ariaLabel="Format" showSearch={true} options={allowed} value={recipe.format} disabled={disabled}
        onChange={changeFormat} /></Field>
      {!tool && <Field label="File names">
        <ComboBox ariaLabel="File names" showSearch={false}
          options={[{value:'variant',label:'Add web or thumb suffix'}, {value:'original',label:'Keep original names'}]}
          value={recipe.fileNaming ?? 'variant'} disabled={disabled}
          onChange={fileNaming => update({fileNaming:fileNaming as Recipe['fileNaming']})} />
      </Field>}
      {!transparent(recipe.format) && <Field label="Fill transparent areas">
        <ComboBox ariaLabel="Fill transparent areas" showSearch={false} options={matteColors}
          value={recipe.matte ?? 'white'} disabled={disabled} onChange={matte => update({matte:matte as Recipe['matte']})} />
      </Field>}
    </div>
    {resize && recipe.crop === 'manual' && (file && source.url
      ? <ImageCropper src={source.url} alt={file.name} value={box} onChange={onCrop} disabled={disabled}
          applyLabel="Apply to all" applyDescription="Apply to all uses the same proportions on every image."
          onApply={count > 1 ? region => onCrop(region, true) : undefined} />
      : <p className="muted">{source.url === '' ? 'Cannot preview this image. Replace it to crop by hand.'
        : file ? 'Loading crop preview…' : 'Add an image to adjust its crop frame.'}</p>)}
    {showSize && <div className="export-size">
      <div className="line">
        <strong>{outputs && source.size && validDimensions
          ? `${recipe.resizeToTarget ? 'Starting dimensions' : 'Estimated export'} · ${outputs.map(dimensionsLabel).join(' + ')}`
          : 'Export dimensions'} </strong>
        {source.size && <span className="muted">Original · {dimensionsLabel(source.size)}</span>}
      </div>
      <p className="muted">{!validDimensions ? 'Enter whole dimensions from 1 to 12,000 px, up to 24 megapixels total.'
        : exact ? (recipe.frameFit === 'pad' ? 'Fits the full image and pads the edges to reach the exact size.'
          : 'Fills the exact width and height with a centered crop and no stretching.')
        : !file ? 'Add an image to see its export dimensions.'
        : source.url === '' ? 'Dimensions unavailable for this preview.'
        : !outputs ? 'Reading image dimensions…'
        : recipe.sizes === 'original' && recipe.format !== 'ico' ? (resize && recipe.crop !== 'fit'
          ? 'Exports the crop at its full pixel size.' : 'Keeps the original pixel dimensions.')
        : 'Fits within the pixel limit and keeps the aspect ratio. Smaller images stay at their current size.'}</p>
    </div>}
    <div className="fine-tune">
      {recipe.removeBackground && subject && <p className="muted">Finds the main subject in photos with busy backgrounds. Fine hair and overlapping objects can be harder to separate.</p>}
      {recipe.removeBackground && !subject && <div className="scale">
        <Slider label="Background tolerance" min={1} max={150} value={recipe.tolerance ?? 48} disabled={disabled} onChange={tolerance => update({tolerance})} />
        <div className="line muted"><span>Similar colors only</span><span>Wider range</span></div>
      </div>}
      {quality && <div className="scale">
        <Slider label={recipe.targetKB ? 'Maximum quality' : 'Quality'} min={1} max={100} value={recipe.quality} disabled={disabled} onChange={quality => update({quality})} />
        <div className="line muted"><span>Smaller file</span><strong>{recipe.quality < 50 ? 'Low detail' : recipe.quality < 80 ? 'Balanced' : recipe.quality < 95 ? 'High detail' : 'Best detail'}</strong><span>More detail</span></div>
      </div>}
      {limit && (!tool || compress) && <div className="limit-setting">
        <div className="line">
          <Checkbox label="Limit file size" checked={!!recipe.targetKB} disabled={disabled}
            onChange={enabled => update({targetKB:enabled ? 250 : undefined, resizeToTarget:enabled && recipe.resizeToTarget})} />
          {recipe.targetKB && <NumberInput ariaLabel="Maximum file size" unit="KB" min={1} max={15360} step={1}
            value={recipe.targetKB} disabled={disabled} onChange={targetKB => update({targetKB})} />}
        </div>
        {recipe.targetKB && !exact && <Checkbox label="Reduce dimensions if needed" checked={!!recipe.resizeToTarget} disabled={disabled}
          onChange={resizeToTarget => update({resizeToTarget})} />}
        <p className="muted">{recipe.targetKB ? (recipe.resizeToTarget
          ? 'Shrinks dimensions to keep quality at 45 or above. If your maximum is lower, it uses that value.'
          : 'Lowers quality as needed and keeps the selected dimensions.') : 'Choose a maximum in KB for each output.'}</p>
      </div>}
      {hint && <p className="muted">{hint}</p>}
    </div>
    {!tool && file && <div className="line edit-extras">
      <ToolbarButton className="quiet-button" disabled={disabled || !validDimensions} onClick={onPreview}><VisibilityIcon />Preview changes</ToolbarButton>
    </div>}
    <div className="run-row"><ToolbarButton className="primary-button" disabled={!canRun} onClick={onRun}>
      <PlayIcon />{disabled ? 'Loading…' : tool?.action ?? (count ? `Run on ${count} image${count === 1 ? '' : 's'}` : 'Run workflow')}
    </ToolbarButton></div>
  </div>;
}
