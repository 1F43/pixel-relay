// Detects animation before images are sent for export.

import { useEffect, useState } from 'react';

type AnimationStatus = 'animated' | 'still' | 'unknown';
const inspections = new WeakMap<File, Promise<AnimationStatus>>();

function tag(bytes: Uint8Array, offset: number, value: string) {
  if (offset + value.length > bytes.length) return false;
  for (let index = 0; index < value.length; index++)
    if (bytes[offset + index] !== value.charCodeAt(index)) return false;
  return true;
}

function gifAnimated(bytes: Uint8Array) {
  const paletteSize = (flags: number) => flags & 128 ? 3 * (2 << (flags & 7)) : 0;
  let cursor = 13 + paletteSize(bytes[10]);
  let frames = 0;
  while (cursor < bytes.length) {
    const block = bytes[cursor++];
    if (block === 0x2c) {
      if (cursor + 9 >= bytes.length) return false;
      if (++frames === 2) return true;
      cursor += 9 + paletteSize(bytes[cursor + 8]) + 1;
    } else if (block === 0x21) cursor++;
    else return false;
    while (cursor < bytes.length) {
      const size = bytes[cursor++];
      if (size === 0) break;
      cursor += size;
    }
  }
  return false;
}

export function hasAnimation(bytes: Uint8Array) {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  if (tag(bytes, 0, 'GIF87a') || tag(bytes, 0, 'GIF89a')) return gifAnimated(bytes);
  if (bytes[0] === 137 && tag(bytes, 1, 'PNG\r\n\x1a\n')) {
    for (let offset = 8; offset + 12 <= bytes.length;) {
      const size = view.getUint32(offset);
      if (size > bytes.length - offset - 12) break;
      if (tag(bytes, offset + 4, 'acTL')) return size === 8 && view.getUint32(offset + 8) > 1;
      if (tag(bytes, offset + 4, 'IDAT')) break;
      offset += 12 + size;
    }
  } else if (tag(bytes, 0, 'RIFF') && tag(bytes, 8, 'WEBP')) {
    for (let offset = 12; offset + 8 <= bytes.length;) {
      const size = view.getUint32(offset + 4, true);
      if (size > bytes.length - offset - 8) break;
      if (size > 0 && tag(bytes, offset, 'VP8X') && (bytes[offset + 8] & 2)) return true;
      if (tag(bytes, offset, 'ANIM')) return true;
      offset += 8 + size + (size & 1);
    }
  } else if (bytes.length >= 16 && tag(bytes, 4, 'ftyp')) {
    const limit = Math.min(view.getUint32(0), bytes.length);
    for (let offset = 8; offset + 4 <= limit; offset += 4)
      if (offset !== 12 && ['avis', 'msf1', 'hevs', 'hevm'].some(brand => tag(bytes, offset, brand))) return true;
  }
  return false;
}

export function inspectAnimation(file: File): Promise<AnimationStatus> {
  let pending = inspections.get(file);
  if (!pending) {
    pending = (async (): Promise<AnimationStatus> => {
      const prefix = new Uint8Array(await file.slice(0, 32).arrayBuffer());
      if (tag(prefix, 4, 'ftyp')) {
        const size = new DataView(prefix.buffer).getUint32(0);
        const header = size <= prefix.length ? prefix : new Uint8Array(await file.slice(0, Math.min(size, 4096)).arrayBuffer());
        return hasAnimation(header) ? 'animated' : 'still';
      }
      if (tag(prefix, 0, '\xff\x0a') || tag(prefix, 4, 'JXL ')) return 'unknown';
      if (!tag(prefix, 0, 'GIF') && !tag(prefix, 1, 'PNG') && !tag(prefix, 8, 'WEBP')) return 'still';
      return hasAnimation(new Uint8Array(await file.arrayBuffer())) ? 'animated' : 'still';
    })().catch((): AnimationStatus => 'unknown');
    inspections.set(file, pending);
  }
  return pending;
}

export function useAnimationInspection(files: readonly File[]) {
  const [results, setResults] = useState<Map<File, AnimationStatus>>(() => new Map());
  useEffect(() => {
    let active = true;
    async function inspect() {
      const next = new Map<File, AnimationStatus>();
      for (const file of files) {
        next.set(file, await inspectAnimation(file));
        if (!active) return;
      }
      setResults(next);
    }
    void inspect();
    return () => { active = false; };
  }, [files]);

  return {
    pending: files.some(file => !results.has(file)),
    animated: files.filter(file => results.get(file) === 'animated').length,
    unknown: files.some(file => results.get(file) === 'unknown')
  };
}
