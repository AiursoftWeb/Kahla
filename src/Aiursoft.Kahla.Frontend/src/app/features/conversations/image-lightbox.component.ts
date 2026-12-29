import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { t } from '../../core/i18n/i18n';

@Component({
  selector: 'kahla-image-lightbox',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="modal-backdrop" (click)="closed.emit()">
      <div class="lightbox-wrap" (click)="$event.stopPropagation()">
        <img [src]="url()" [alt]="t('discover.preview', 'Preview')" class="lightbox-img" />
        <div class="lightbox-bar">
          <a [href]="url()" target="_blank" rel="noopener noreferrer" class="btn btn-sm">{{ t('chat.openOriginal', 'Open Original') }}</a>
          <button type="button" class="btn btn-sm btn-primary" (click)="closed.emit()">{{ t('common.close', 'Close') }}</button>
        </div>
      </div>
    </div>
  `,
  styles: [`
    .lightbox-wrap {
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 12px;
      max-width: 92vw;
      max-height: 92vh;
    }

    .lightbox-img {
      max-width: 90vw;
      max-height: 80vh;
      border-radius: 10px;
      box-shadow: var(--shadow-md);
    }

    .lightbox-bar {
      display: flex;
      gap: 10px;
    }
  `]
})
export class ImageLightboxComponent {
  readonly url = input.required<string>();
  readonly closed = output<void>();
  readonly t = t;
}
