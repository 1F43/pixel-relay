// Defines editing recipes, presets, and shared client helpers.

export type Format = 'auto' | 'webp' | 'jpeg' | 'png' | 'bmp' | 'gif' | 'avif' | 'tiff' | 'png8' | 'webp-lossless' | 'jxl' | 'jp2' | 'ico' | 'psd' | 'qoi' | 'tga';
export type Sizes = 'original' | 'web' | 'thumbnail' | 'both' | 'custom' | 'exact';
export type CropBox = { x: number; y: number; width: number; height: number };
export const fullFrame: CropBox = {x: 0, y: 0, width: 1, height: 1};
export type Recipe = {
  format: Format; sizes: Sizes; quality: number; crop: 'fit' | 'square' | 'manual' | 'portrait' | 'wide';
  removeBackground: boolean; tolerance?: number; maxEdge?: number; targetKB?: number;
  backgroundMode?: 'subject' | 'plain'; width?: number; height?: number; resizeToTarget?: boolean;
  matte?: 'white' | 'black';
  frameFit?: 'fill' | 'pad';
  fileNaming?: 'variant' | 'original';
};
export type ImageState = 'Queued' | 'Processing' | 'Ready' | 'Failed';
export type Output = {
  id: string; fileName: string; contentType: string; width: number; height: number; bytes: number;
  hasAlignedSource?: boolean; hasMaskPreview?: boolean; keptOriginal?: boolean;
};
export type MaskPoint = {x: number; y: number};
export type MaskStroke = {mode: 'restore' | 'erase'; radius: number; points: MaskPoint[]};
export type BatchImage = { id: string; originalName: string; sourceToken?: string; sourceBytes: number; state: ImageState; attempts: number; error: string | null; outputs: Output[] };
export type Batch = { id: string; createdAt: string; expiresAtUtc: string | null; recipe: Recipe; images: BatchImage[] };

export const baseRecipe: Recipe = { format: 'webp', sizes: 'both', quality: 82, crop: 'fit', removeBackground: false };
export const tools = [
  { id: 'compress', title: 'Compress', description: 'Reduce file size by quality or set a limit in KB.', action: 'Compress images', recipe: { format: 'auto', sizes: 'original', quality: 68 } },
  { id: 'resize', title: 'Resize', description: 'Crop by hand, resize to exact dimensions, or use a web preset.', action: 'Resize images', recipe: { sizes: 'web' } },
  { id: 'convert', title: 'Convert', description: 'Convert to AVIF, JPEG XL, ICO, TIFF and more.', action: 'Convert images', recipe: { sizes: 'original' } },
  { id: 'background', title: 'Remove background', description: 'Cut out the subject or remove a plain backdrop. Export with transparency.', action: 'Remove background', recipe: { removeBackground: true, backgroundMode: 'subject', sizes: 'original', format: 'png' } }
] as const satisfies readonly { id: string; title: string; description: string; action: string; recipe: Partial<Recipe> }[];
export type Tool = typeof tools[number];
export type Preset = { name: string; recipe: Recipe; cropBox?: CropBox };
export const presets: Preset[] = [
  { name: 'Website photos', recipe: baseRecipe },
  { name: 'Square cards', recipe: { ...baseRecipe, crop: 'square' } },
  { name: 'Transparent graphics', recipe: { ...baseRecipe, removeBackground: true, format: 'png', sizes: 'original' } }
];

export const isRunning = (batch: Batch) => batch.images.some(image => image.state === 'Queued' || image.state === 'Processing');
export const hasValidDimensions = (recipe: Recipe) => recipe.sizes !== 'exact' || (
  Number.isInteger(recipe.width) && Number.isInteger(recipe.height) &&
  recipe.width! >= 1 && recipe.width! <= 12000 && recipe.height! >= 1 && recipe.height! <= 12000 &&
  recipe.width! * recipe.height! <= 24_000_000
);
export const originalUrl = (batch: string, image: string) => `/api/batches/${batch}/images/${image}/original`;
export const outputUrl = (batch: string, output: string) => `/api/batches/${batch}/outputs/${output}`;
export const previewUrl = (batch: string, output: string) => outputUrl(batch, output) + '?preview=true';
export const outputViewUrl = (batch: string, output: string, view: 'aligned-source' | 'mask-source' | 'mask-preview') =>
  outputUrl(batch, output) + '?view=' + view;
export const downloadUrl = (batch: Batch) => {
  const outputs = batch.images.flatMap(image => image.outputs);
  return outputs.length === 1 && batch.images.length === 1
    ? outputUrl(batch.id, outputs[0].id) + '?download=true' : `/api/batches/${batch.id}/zip`;
};
export const bytesLabel = (bytes: number) => bytes >= 1_048_576 ? `${(bytes / 1_048_576).toFixed(1)} MB`
  : bytes >= 1024 ? `${Math.round(bytes / 1024)} KB` : `${bytes} B`;

export class ApiError extends Error {
  constructor(readonly status: number, message: string) {
    super(message);
  }
}

export async function request<T>(url: string, options?: RequestInit): Promise<T> {
  const response = await fetch(url, options);
  if (!response.ok) {
    const problem = await response.json().catch(() => null);
    const fallback = response.status === 404 ? 'This batch could not be found.' : `Request failed (${response.status}). Try again.`;
    throw new ApiError(response.status, typeof problem?.error === 'string' ? problem.error : fallback);
  }
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export function stored<T>(key: string, fallback: T): T {
  try { return JSON.parse(localStorage.getItem(key) || 'null') ?? fallback; }
  catch { return fallback; }
}

export function persist(key: string, value: unknown) {
  try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* Session state remains available. */ }
}
