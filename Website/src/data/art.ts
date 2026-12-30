const round = (value: number) => Math.round(value * 10) / 10;

interface Wave {
  width: number;
  y: number;
  height: number;
  period: number;
  phase?: number;
  detail?: number;
}

export const wave = ({ width, y, height, period, phase = 0, detail = 0.4 }: Wave) => {
  const points: string[] = [];
  for (let x = 0; x <= width; x += 6) {
    const turn = (2 * Math.PI * x) / period;
    const value = (Math.sin(turn + phase) + detail * Math.sin(turn * 3 + phase * 1.7)) / (1 + detail);
    points.push(`${round(x)} ${round(y + height * value)}`);
  }
  return `M${points.join('L')}`;
};

export const voice = (count: number, seed: number) =>
  Array.from({ length: count }, (_, index) => {
    const slow = Math.abs(Math.sin(index * 0.41 + seed) * Math.cos(index * 0.17 + seed * 2));
    const fast = Math.abs(Math.sin(index * 1.9 + seed * 3));
    return round(0.12 + 0.62 * slow + 0.26 * fast * slow + 0.06 * fast);
  });

export const rings = (count: number, first: number, gap: number) =>
  Array.from({ length: count }, (_, index) => first + index * gap);

export const cell = (x: number, y: number, radius: number) =>
  `M${Array.from({ length: 6 }, (_, index) => {
    const angle = (Math.PI / 3) * index + Math.PI / 6;
    return `${round(x + radius * Math.cos(angle))} ${round(y + radius * Math.sin(angle))}`;
  }).join('L')}Z`;

export const cells = (columns: number, rows: number, radius: number) => {
  const step = radius * Math.sqrt(3);
  return Array.from({ length: columns * rows }, (_, index) => {
    const row = Math.floor(index / columns);
    return cell((index % columns) * step + (row % 2 ? step / 2 : 0), row * radius * 1.5, radius - 1.5);
  });
};
