/**
 * UXV-22: text of the light theme reads at 4.5:1 or better on every surface it is put on. The colours are read from
 * `index.css`, so a new value is checked too.
 */

import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';

const css = readFileSync(resolve(dirname(fileURLToPath(import.meta.url)), '../../index.css'), 'utf8');
const light = css.slice(css.indexOf(':root'), css.indexOf("[data-theme='dark']"));
const colour = (name) => light.match(new RegExp(`--color-${name}: (#[0-9a-f]{6});`))[1];

function luminance(hex) {
  const [red, green, blue] = [1, 3, 5].map((at) => {
    const channel = parseInt(hex.slice(at, at + 2), 16) / 255;
    return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
}

function contrast(first, second) {
  const [dark, bright] = [luminance(first), luminance(second)].sort((a, b) => a - b);
  return (bright + 0.05) / (dark + 0.05);
}

describe('light theme contrast', () => {
  const surfaces = ['background', 'surface', 'surface-alt', 'surface-hover', 'warning-soft'];
  it.each(['text-secondary', 'text-muted', 'warning'])('%s reads on every surface', (name) => {
    for (const surface of surfaces) expect(contrast(colour(name), colour(surface)), surface).toBeGreaterThanOrEqual(4.5);
  });
});
