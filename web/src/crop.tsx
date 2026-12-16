// Loads source previews and estimates export dimensions.

import { useEffect, useState } from 'react';
import { cropRegionPixels } from '@fae-suite/ui/controls';
import type { CropBox, Recipe } from './model';

const browserPreviews = new WeakMap<File, Promise<Blob>>();

function previewBlob(file: File) {
  if (/\.(jpe?g|jfif|png|webp|avif|gif|bmp)$/i.test(file.name)) return Promise.resolve(file);
  let pending = browserPreviews.get(file);
  if (!pending) {
    const form = new FormData();
    form.append('file', file);
    pending = fetch('/api/source-preview', {method:'POST', body:form}).then(response => {
      if (!response.ok) throw new Error('Preview unavailable');
      return response.blob();
    });
    browserPreviews.set(file, pending);
  }
  return pending;
}

export function useImage(file?: File) {
  const [image, setImage] = useState<{file: File; url: string}>();
  useEffect(() => {
    if (!file) return;
    let active = true;
    let url: string | undefined;
    previewBlob(file).then(blob => {
      if (!active) return;
      url = URL.createObjectURL(blob);
      setImage({file, url});
    }).catch(() => {
      browserPreviews.delete(file);
      if (active) setImage({file, url:''});
    });
    return () => { active = false; if (url) URL.revokeObjectURL(url); };
  }, [file]);
  return image && image.file === file ? image.url : undefined;
}

export type Dimensions = { width: number; height: number };

export function useCropSource(file?: File) {
  const url = useImage(file);
  const [loaded, setLoaded] = useState<{ url: string; size?: Dimensions }>();
  useEffect(() => {
    if (!url) return;
    const image = new window.Image();
    image.onload = () => setLoaded({ url, size: { width: image.naturalWidth, height: image.naturalHeight } });
    image.onerror = () => setLoaded({ url });
    image.src = url;
    return () => { image.onload = image.onerror = null; };
  }, [url]);
  if (url === '' || (loaded && loaded.url === url && !loaded.size)) return { url: '', size: undefined };
  return { url, size: loaded?.url === url ? loaded?.size : undefined };
}

export function dimensionsLabel(size: Dimensions) {
  return `${size.width.toLocaleString()} × ${size.height.toLocaleString()} px`;
}

export function exportDimensions(size: Dimensions, recipe: Recipe, box: CropBox) {
  if (recipe.sizes === 'exact') return [{width: recipe.width ?? 1080, height: recipe.height ?? 1080}];
  const ratios = { square: 1, portrait: 4 / 5, wide: 16 / 9 };
  const ratio = recipe.crop === 'fit' || recipe.crop === 'manual' ? undefined : ratios[recipe.crop];
  const cropWidth = ratio ? Math.min(size.width, size.height * ratio) : size.width;
  const cropped = recipe.crop === 'manual' ? cropRegionPixels(box, size) : {
    width: Math.max(1, Math.round(cropWidth)),
    height: ratio ? Math.max(1, Math.round(cropWidth / ratio)) : size.height,
  };
  const limits = { original: Infinity, web: 1600, thumbnail: 400, custom: recipe.maxEdge ?? 1200 };
  const edges = recipe.sizes === 'both' ? [limits.web, limits.thumbnail] : [limits[recipe.sizes]];
  return edges.map(edge => {
    const limit = recipe.format === 'ico' ? Math.min(edge, 256) : edge;
    const scale = Math.min(1, limit / Math.max(cropped.width, cropped.height));
    return {
      width: Math.max(1, Math.round(cropped.width * scale)),
      height: Math.max(1, Math.round(cropped.height * scale)),
    };
  });
}
