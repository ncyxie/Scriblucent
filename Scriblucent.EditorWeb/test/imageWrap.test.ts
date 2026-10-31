import { describe, expect, it } from 'vitest';
import { wrapBands } from '../src/imageWrap';

describe('picture exclusion rectangles', () => {
  it('keeps disjoint vertical bands independent, including switching sides', () => {
    expect(wrapBands([
      { left: 0, right: 224, top: 20, bottom: 200, full:false },
      { left: 776, right: 1000, top: 300, bottom: 450, full:false },
    ],1000)).toEqual([{ top:20,bottom:200,left:224,right:0 },{ top:300,bottom:450,left:0,right:224 }]);
  });
  it('preserves a usable lane between pictures on opposite sides', () => {
    expect(wrapBands([
      { left:0,right:224,top:20,bottom:200,full:false },
      { left:776,right:1000,top:30,bottom:180,full:false },
    ],1000)).toEqual([{ top:20,bottom:200,left:224,right:224 }]);
  });
  it('combines overlapping images without allowing text into any exclusion', () => {
    expect(wrapBands([
      { left:200,right:600,top:20,bottom:200,full:false },
      { left:400,right:800,top:30,bottom:250,full:false },
    ],1000)).toEqual([{ top:20,bottom:250,left:1000,right:0 }]);
  });
  it('reserves a full-width band when no practical lane remains or Top/Bottom is requested', () => {
    expect(wrapBands([{left:10,right:990,top:0,bottom:200,full:false}],1000)[0].left).toBe(1000);
    expect(wrapBands([{left:300,right:500,top:40,bottom:240,full:true}],1000)[0]).toEqual({top:40,bottom:240,left:1000,right:0});
  });
});
