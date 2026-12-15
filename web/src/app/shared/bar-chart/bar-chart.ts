import { Component, computed, input } from '@angular/core';
import { DailyActivity } from '../../core/models';

@Component({
  selector: 'app-bar-chart',
  template: `
    @if (bars().length) {
      <svg viewBox="0 0 600 160" preserveAspectRatio="none" class="chart">
        <line x1="0" y1="140" x2="600" y2="140" class="axis" />
        @for (bar of bars(); track bar.key) {
          <rect [attr.x]="bar.x" [attr.y]="bar.y" [attr.width]="bar.w" [attr.height]="bar.h" rx="2">
            <title>{{ bar.label }} — {{ bar.entries }} entries</title>
          </rect>
        }
      </svg>
    } @else {
      <p class="empty">No activity in this period.</p>
    }
  `,
  styles: `
    .chart { width: 100%; height: 160px; }
    rect { fill: var(--accent); opacity: 0.85; }
    rect:hover { opacity: 1; }
    .axis { stroke: var(--line); stroke-width: 1; }
    .empty { color: var(--muted); font-size: 0.875rem; margin: 2rem 0; }
  `
})
export class BarChart {
  readonly data = input<DailyActivity[]>([]);

  readonly bars = computed(() => {
    const rows = this.data();
    if (!rows.length) return [];

    const max = Math.max(...rows.map(r => r.volumeMinor), 1);
    const slot = 600 / rows.length;
    const width = Math.max(3, slot - 6);

    return rows.map(row => {
      const height = Math.max(1, (row.volumeMinor / max) * 130);

      return {
        key: row.day,
        x: rows.indexOf(row) * slot + (slot - width) / 2,
        y: 140 - height,
        w: width,
        h: height,
        entries: row.entries,
        label: new Date(row.day).toLocaleDateString(undefined, { month: 'short', day: 'numeric' })
      };
    });
  });
}