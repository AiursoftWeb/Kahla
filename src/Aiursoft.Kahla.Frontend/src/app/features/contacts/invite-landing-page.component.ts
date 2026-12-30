import { Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { t } from '../../core/i18n/i18n';
import { SoftInvitePreviewResponse } from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { extractInviteToken, formatInviteRemaining } from '../../core/utils/invite-utils';

@Component({
  selector: 'kahla-invite-landing-page',
  standalone: true,
  templateUrl: './invite-landing-page.component.html',
  styleUrl: './invite-landing-page.component.css'
})
export class InviteLandingPageComponent implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  private readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly loading = signal(true);
  readonly joining = signal(false);
  readonly error = signal(false);
  readonly preview = signal<SoftInvitePreviewResponse | null>(null);

  private currentToken = '';
  private querySub?: Subscription;

  ngOnInit(): void {
    this.querySub = this.route.queryParamMap.subscribe((params) => {
      const token = extractInviteToken(params.get('token') ?? '');
      this.currentToken = token;
      if (!token) {
        this.loading.set(false);
        this.error.set(true);
        this.preview.set(null);
        return;
      }
      void this.loadPreview(token);
    });
  }

  ngOnDestroy(): void {
    this.querySub?.unsubscribe();
  }

  expiryLabel(iso?: string): { expired: boolean; label: string } {
    return formatInviteRemaining(iso);
  }

  goHome(): void {
    void this.router.navigate(['/conversations']);
  }

  private async loadPreview(token: string): Promise<void> {
    this.loading.set(true);
    this.error.set(false);
    try {
      const res = await this.api.inspectSoftInvite(token);
      this.preview.set(res);
    } catch {
      this.preview.set(null);
      this.error.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  async acceptInvite(preview: SoftInvitePreviewResponse): Promise<void> {
    if (preview.alreadyJoined) {
      await this.router.navigate(['/conversations', preview.threadId]);
      return;
    }
    this.joining.set(true);
    try {
      const detail = await this.api.completeSoftInvite(this.currentToken);
      await this.store.refreshThreads();
      this.store.showToast(t('toast.joinedGroup', 'Joined {0}.', detail.name));
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      await this.store.refreshThreads();
      if (this.store.threads().some((t) => t.id === preview.threadId)) {
        await this.router.navigate(['/conversations', preview.threadId]);
        return;
      }
      this.error.set(true);
      this.preview.set(null);
    } finally {
      this.joining.set(false);
    }
  }
}
