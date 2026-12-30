import { ChangeDetectionStrategy, Component, HostListener, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Subscription, filter } from 'rxjs';
import { getCurrentLocale, t } from './core/i18n/i18n';
import { ThreadSummary } from './core/models/api.models';
import { KahlaApiService } from './core/services/kahla-api.service';
import { BeforeInstallPromptEvent, KahlaStoreService } from './core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from './shared/thread-avatar.component';
import { NewGroupModalComponent } from './shared/new-group-modal.component';

type LeftTab = 'kahla' | 'contacts' | 'me';
type ContactsSubTab = 'people' | 'groups';

@Component({
  selector: 'kahla-root',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterOutlet, RouterLink, RouterLinkActive, KahlaThreadAvatarComponent, NewGroupModalComponent],
  templateUrl: './app.component.html',
  styleUrl: './app.component.css'
})
export class AppComponent implements OnInit, OnDestroy {
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly filterText = signal('');
  readonly contactsFilterText = signal('');
  readonly contactsSubTab = signal<ContactsSubTab>('people');
  readonly currentUrl = signal('/conversations');
  readonly leftTab = signal<LeftTab>('kahla');
  readonly legalChecked = signal(false);
  readonly acceptingLegal = signal(false);
  readonly legalError = signal<string | null>(null);

  private navSub?: Subscription;
  private viewportRafId: number | null = null;
  private readonly onViewportEvent = (): void => {
    this.scheduleViewportSync();
  };

  readonly filteredThreads = computed(() => {
    const q = this.filterText().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter(
      (t) =>
        t.name.toLowerCase().includes(q) ||
        (t.lastMessagePreview ?? '').toLowerCase().includes(q)
    );
  });

  readonly filteredThreadRows = computed(() => {
    const list = this.filteredThreads();
    const me = this.store.session()?.id;
    const now = new Date();
    const todayKey = now.getFullYear() * 10000 + now.getMonth() * 100 + now.getDate();
    return list.map((thread) => {
      const iso = thread.lastMessageTime || thread.createTime;
      let shortTime = '';
      if (iso) {
        const d = new Date(iso);
        if (!Number.isNaN(d.getTime())) {
          const dayKey = d.getFullYear() * 10000 + d.getMonth() * 100 + d.getDate();
          shortTime = dayKey === todayKey
            ? d.toLocaleTimeString(getCurrentLocale(), { hour: '2-digit', minute: '2-digit' })
            : d.toLocaleDateString(getCurrentLocale(), { month: 'short', day: 'numeric' });
        }
      }
      return {
        thread,
        shortTime,
        isMine: !!me && thread.lastMessageSenderId === me
      };
    });
  });

  readonly filteredContacts = computed(() => {
    const q = this.contactsFilterText().trim().toLowerCase();
    const list = this.store.contacts();
    if (!q) return list;
    return list.filter(
      (c) =>
        c.user.displayName.toLowerCase().includes(q) ||
        c.user.userName.toLowerCase().includes(q)
    );
  });

  readonly filteredGroups = computed(() => {
    const q = this.contactsFilterText().trim().toLowerCase();
    const list = this.store.threads().filter((t) => !t.isDirectMessage);
    if (!q) return list;
    return list.filter((g) => g.name.toLowerCase().includes(q));
  });

  readonly leftHeaderTitle = computed(() => {
    switch (this.leftTab()) {
      case 'contacts':
        return t('nav.contacts', 'Contacts');
      case 'me':
        return t('nav.me', 'Me');
      default: {
        const name = this.store.session()?.projectName?.trim();
        if (!name || name === 'Aiursoft Kahla') {
          return 'Kahla';
        }
        return name;
      }
    }
  });

  readonly mobileView = computed<'list' | 'chat' | 'detail'>(() => {
    const url = this.currentUrl();
    if (/^\/conversations\/\d+/.test(url)) {
      return 'chat';
    }
    if (
      url.startsWith('/discover') ||
      url.startsWith('/blocks') ||
      url.startsWith('/user/') ||
      url.startsWith('/invite') ||
      url.startsWith('/theme') ||
      url.startsWith('/settings') ||
      url.startsWith('/about') ||
      url.startsWith('/share')
    ) {
      return 'detail';
    }
    return 'list';
  });

  ngOnInit(): void {
    const initial = this.router.url || '/conversations';
    this.syncRouteState(initial);
    this.navSub = this.router.events
      .pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd))
      .subscribe((e) => {
        this.syncRouteState(e.urlAfterRedirects || e.url);
      });
    this.syncViewportNow();
    if (typeof window !== 'undefined') {
      window.visualViewport?.addEventListener('resize', this.onViewportEvent);
      window.visualViewport?.addEventListener('scroll', this.onViewportEvent);
      window.addEventListener('resize', this.onViewportEvent);
    }
    void this.store.initialize();
  }

  ngOnDestroy(): void {
    this.navSub?.unsubscribe();
    if (typeof window !== 'undefined') {
      window.visualViewport?.removeEventListener('resize', this.onViewportEvent);
      window.visualViewport?.removeEventListener('scroll', this.onViewportEvent);
      window.removeEventListener('resize', this.onViewportEvent);
      if (this.viewportRafId !== null) {
        window.cancelAnimationFrame(this.viewportRafId);
        this.viewportRafId = null;
      }
    }
  }

  private scheduleViewportSync(): void {
    if (typeof window === 'undefined' || this.viewportRafId !== null) {
      return;
    }
    this.viewportRafId = window.requestAnimationFrame(() => {
      this.viewportRafId = null;
      this.syncViewportNow();
    });
  }

  private syncViewportNow(): void {
    if (typeof window === 'undefined' || typeof document === 'undefined') {
      return;
    }
    const vv = window.visualViewport;
    const height = Math.max(200, Math.round(vv ? vv.height : window.innerHeight));
    const offsetTop = vv ? Math.max(0, Math.round(vv.offsetTop)) : 0;
    const keyboardOpen = vv ? (window.innerHeight - vv.height) > 100 : false;
    const root = document.documentElement;
    root.style.setProperty('--app-height', `${height}px`);
    root.style.setProperty('--app-offset-top', `${offsetTop}px`);
    root.setAttribute('data-keyboard-open', keyboardOpen ? 'true' : 'false');
    if ((!keyboardOpen || offsetTop > 0) && window.scrollY !== 0) {
      window.scrollTo(0, 0);
    }
    this.store.viewportHeight.set(height);
  }

  private syncRouteState(url: string): void {
    this.currentUrl.set(url);
    if (
      url.startsWith('/me') ||
      url.startsWith('/theme') ||
      url.startsWith('/settings') ||
      url.startsWith('/about')
    ) {
      this.leftTab.set('me');
    } else if (
      url.startsWith('/contacts') ||
      url.startsWith('/discover') ||
      url.startsWith('/blocks') ||
      url.startsWith('/user/')
    ) {
      this.leftTab.set('contacts');
    } else {
      this.leftTab.set('kahla');
    }
  }

  selectTab(event: Event, tab: LeftTab): void {
    event.preventDefault();
    this.leftTab.set(tab);
    if (tab === 'kahla') {
      void this.router.navigate(['/conversations']);
    } else if (tab === 'contacts') {
      void this.store.refreshContactsAndBlocks();
      void this.router.navigate(['/contacts']);
    } else {
      const url = this.currentUrl();
      if (!url.startsWith('/theme') && !url.startsWith('/settings') && !url.startsWith('/about')) {
        void this.router.navigate(['/me']);
      }
    }
  }

  @HostListener('window:beforeinstallprompt', ['$event'])
  onBeforeInstallPrompt(event: Event): void {
    event.preventDefault();
    this.store.pwaInstallPrompt.set(event as BeforeInstallPromptEvent);
  }

  @HostListener('window:keydown.escape')
  onEscape(): void {
    if (this.store.newGroupModalOpen()) {
      this.closeNewGroupModal();
    }
  }

  isThreadSelected(threadId: number): boolean {
    return (
      this.store.activeThreadId() === threadId &&
      /^\/conversations\/\d+/.test(this.currentUrl())
    );
  }

  isMyLastMessage(thread: ThreadSummary): boolean {
    const me = this.store.session()?.id;
    return !!me && thread.lastMessageSenderId === me;
  }

  openThread(threadId: number): void {
    void this.router.navigate(['/conversations', threadId]);
  }

  isProfileSelected(userId: string): boolean {
    return this.currentUrl() === `/user/${encodeURIComponent(userId)}` || this.currentUrl() === `/user/${userId}`;
  }

  openUserProfile(userId: string): void {
    void this.router.navigate(['/user', userId], { state: { returnTo: '/contacts' } });
  }

  async messageContact(event: Event, userId: string): Promise<void> {
    event.stopPropagation();
    try {
      const detail = await this.api.createOrGetDirect(userId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast(t('toast.directFailed', 'Unable to start direct message.'));
    }
  }

  openNewGroupModal(): void {
    this.store.newGroupModalOpen.set(true);
  }

  closeNewGroupModal(): void {
    this.store.newGroupModalOpen.set(false);
  }

  onGroupCreated(threadId: number): void {
    this.store.newGroupModalOpen.set(false);
    void this.router.navigate(['/conversations', threadId]);
  }

  async installPwa(): Promise<void> {
    const prompt = this.store.pwaInstallPrompt();
    if (!prompt) return;
    await prompt.prompt();
    this.store.pwaInstallPrompt.set(null);
  }

  formatShortTime(iso: string | null): string {
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    const now = new Date();
    const sameDay =
      d.getFullYear() === now.getFullYear() &&
      d.getMonth() === now.getMonth() &&
      d.getDate() === now.getDate();
    if (sameDay) {
      return d.toLocaleTimeString(getCurrentLocale(), { hour: '2-digit', minute: '2-digit' });
    }
    return d.toLocaleDateString(getCurrentLocale(), { month: 'short', day: 'numeric' });
  }

  async onAcceptLegalTerms(): Promise<void> {
    if (!this.legalChecked() || this.acceptingLegal()) {
      return;
    }
    this.acceptingLegal.set(true);
    this.legalError.set(null);
    try {
      const ok = await this.store.acceptLegalTerms();
      if (!ok) {
        this.legalError.set(t('legalGate.failed', 'Unable to record your confirmation right now. Please try again.'));
      }
    } finally {
      this.acceptingLegal.set(false);
    }
  }

  async onSignOut(event: Event, form: HTMLFormElement): Promise<void> {
    event.preventDefault();
    try {
      await this.store.prepareSignOut();
    } finally {
      form.submit();
    }
  }
}
