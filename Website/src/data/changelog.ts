export interface Release {
  version: string;
  date: string;
  added?: string[];
  changed?: string[];
  fixed?: string[];
  upgrade?: string[];
}

export const releases: Release[] = [];
