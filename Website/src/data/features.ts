import type { Dictionary } from '../i18n/en';

export const featureIds = ['listen', 'record', 'key-numbers', 'data'] as const;

export type FeatureId = (typeof featureIds)[number];

export interface FeatureText {
  title: string;
  body: string;
  points: string[];
  note?: string;
}

export const publishedFeatures = (texts: Dictionary['features']) =>
  featureIds.flatMap((id) => {
    const text = texts[id];
    return text ? [{ id, text }] : [];
  });
