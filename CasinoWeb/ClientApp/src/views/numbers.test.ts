import { describe, expect, it } from 'vitest';

import { percentText, signedAmount, signedAverage } from '@/views/numbers';

describe('numbers', () => {
  it('shows an amount with its sign and no sign for zero', () => {
    expect(signedAmount(1200)).toBe('+1,200');
    expect(signedAmount(-30)).toBe('-30');
    expect(signedAmount(0)).toBe('0');
  });

  it('shows an average with one decimal and its sign', () => {
    expect(signedAverage(5)).toBe('+5.0');
    expect(signedAverage(-0.54)).toBe('-0.5');
    expect(signedAverage(0)).toBe('0.0');
  });

  it('shows a rate with one decimal', () => {
    expect(percentText(75)).toBe('75.0%');
    expect(percentText(33.333)).toBe('33.3%');
  });
});
