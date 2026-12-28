import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

@Component({
  selector: 'kahla-thread-avatar',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (showGrid()) {
      <div
        class="avatar-grid"
        role="img"
        [attr.aria-label]="name() || 'Group avatar'"
        [attr.data-grid-count]="gridTiles().length"
        [style.width.px]="size()"
        [style.height.px]="size()"
        [style.border-radius.px]="gridRadius()"
      >
        @for (row of gridRows(); track $index) {
          <div class="avatar-grid-row">
            @for (tile of row; track $index) {
              <img
                [src]="tile"
                alt=""
                class="avatar-grid-tile"
                [style.width.px]="tileSize()"
                [style.height.px]="tileSize()"
                loading="lazy"
              />
            }
          </div>
        }
      </div>
    } @else {
      <img
        [src]="singleSrc()"
        [alt]="name()"
        class="avatar-single"
        [style.width.px]="size()"
        [style.height.px]="size()"
      />
    }
  `,
  styles: [`
    :host {
      display: inline-flex;
      flex-shrink: 0;
      line-height: 0;
    }

    .avatar-single {
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
    }

    .avatar-grid {
      box-sizing: border-box;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 2px;
      padding: 2px;
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
      overflow: hidden;
    }

    .avatar-grid-row {
      display: flex;
      align-items: center;
      justify-content: center;
      gap: 2px;
      width: 100%;
    }

    .avatar-grid-tile {
      border-radius: 2px;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
      flex-shrink: 0;
    }
  `]
})
export class KahlaThreadAvatarComponent {
  readonly iconUrl = input.required<string>();
  readonly name = input<string>('');
  readonly isDirectMessage = input<boolean>(false);
  readonly hasCustomIcon = input<boolean>(false);
  readonly memberAvatarUrls = input<readonly string[]>([]);
  readonly size = input<number>(48);

  readonly showGrid = computed(
    () => !this.isDirectMessage() && !this.hasCustomIcon() && this.memberAvatarUrls().length >= 2
  );

  readonly singleSrc = computed(() => {
    if (!this.isDirectMessage() && !this.hasCustomIcon() && this.memberAvatarUrls().length === 1) {
      return this.memberAvatarUrls()[0];
    }
    return this.iconUrl();
  });

  readonly gridTiles = computed(() => this.memberAvatarUrls().slice(0, 9));

  readonly gridRadius = computed(() => Math.max(6, Math.round(this.size() * 0.22)));

  readonly cols = computed(() => (this.gridTiles().length <= 4 ? 2 : 3));

  readonly tileSize = computed(() =>
    this.cols() === 2
      ? Math.max(8, Math.floor((this.size() - 8) / 2))
      : Math.max(6, Math.floor((this.size() - 10) / 3))
  );

  readonly gridRows = computed<string[][]>(() => {
    const t = this.gridTiles();
    switch (t.length) {
      case 2:
        return [t.slice(0, 2)];
      case 3:
        return [t.slice(0, 1), t.slice(1, 3)];
      case 4:
        return [t.slice(0, 2), t.slice(2, 4)];
      case 5:
        return [t.slice(0, 2), t.slice(2, 5)];
      case 6:
        return [t.slice(0, 3), t.slice(3, 6)];
      case 7:
        return [t.slice(0, 1), t.slice(1, 4), t.slice(4, 7)];
      case 8:
        return [t.slice(0, 2), t.slice(2, 5), t.slice(5, 8)];
      default:
        return [t.slice(0, 3), t.slice(3, 6), t.slice(6, 9)];
    }
  });
}
