import { describe, expect, it } from 'vitest';
import { svgSize } from '../src/svg';

const size = (attributes: string) => svgSize(new DOMParser().parseFromString(`<svg xmlns="http://www.w3.org/2000/svg" ${attributes}/>`, 'image/svg+xml').documentElement);

describe('the size an SVG has by itself', () => {
  it('is its own, in any unit', () => {
    expect(size('width="24" height="12"')).toMatchObject({ width: 24, height: 12, box: false });
    expect(size('width="1in" height="72pt"')).toMatchObject({ width: 96, height: 96 });
  });
  it('comes from the view box where it says nothing usable', () => {
    expect(size('viewBox="0 0 300 160"')).toMatchObject({ width: 300, height: 160, box: true });
    expect(size('width="100%" viewBox="-8 -8, 640 320"')).toMatchObject({ width: 640, height: 320 });
    expect(size('width="50" viewBox="0 0 100 200"')).toMatchObject({ width: 50, height: 100 });
    expect(size('')).toMatchObject({ width: 300, height: 150 });
  });
});
