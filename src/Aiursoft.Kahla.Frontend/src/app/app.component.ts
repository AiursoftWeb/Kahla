import { ChangeDetectionStrategy, Component, HostListener, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Subscription, filter } from 'rxjs';
import { getCurrentLocale, t } from './core/i18n/i18n';
import { ThreadSummary } from './core/models/api.models';
import { KahlaApiService } from './core/services/kahla-api.service';
import { BeforeInstallPromptEvent, KahlaStoreService } from './core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from './shared/thread-avatar.component';

type LeftTab = 'kahla' | 'contacts' | 'me';
type ContactsSubTab = 'people' | 'groups';

@Component({
  selector: 'kahla-root',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterOutlet, RouterLink, RouterLinkActive, KahlaThreadAvatarComponent],
  template: `
    <div class="shell" [attr.data-mobile-view]="mobileView()">
      <span id="kahla-user-email" class="sr-only">{{ store.session()?.email || '' }}</span>

      <aside class="left-pane" [attr.aria-label]="t('nav.leftPaneAria', 'Kahla navigation and conversations')">
        <header class="kahla-topbar kahla-topbar-float left-topbar">
          <div class="kahla-topbar-title truncate">{{ leftHeaderTitle() }}</div>
        </header>

        <div
          id="kahla-conn-status"
          [class.sr-only]="store.connectionState() === 'connected'"
          class="conn-banner"
          [attr.data-state]="store.connectionState()"
          role="status"
          aria-live="polite"
        >
          @if (store.connectionState() === 'connecting') {
            <span class="conn-spinner" aria-hidden="true"></span>
            <span>{{ t('conn.reconnecting', 'Reconnecting...') }}</span>
          } @else {
            <span>{{ t('conn.offlineBanner', 'Offline — messages will queue locally') }}</span>
          }
        </div>

        <div class="left-scroll" [class.has-conn-banner]="store.connectionState() !== 'connected'">
          @if (leftTab() === 'kahla') {
            <div class="left-search-row">
              <div class="search-box">
                <svg class="search-icon" viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                <input
                  class="search-input"
                  type="search"
                  [ngModel]="filterText()"
                  (ngModelChange)="filterText.set($event)"
                  [placeholder]="t('nav.searchPlaceholder', 'Search...')"
                  [attr.aria-label]="t('nav.searchConversationsAria', 'Search conversations')"
                />
                @if (filterText()) {
                  <button
                    type="button"
                    class="search-clear"
                    [attr.aria-label]="t('common.clearSearch', 'Clear search')"
                    (click)="filterText.set('')"
                  >
                    &times;
                  </button>
                }
              </div>
              <button
                id="btn-new-group"
                type="button"
                class="search-add-btn"
                [title]="t('group.createTitle', 'Create New Group')"
                [attr.aria-label]="t('group.createTitle', 'Create New Group')"
                (click)="openNewGroupModal()"
              >
                <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>
              </button>
            </div>

            <div class="thread-items" role="list">
              @if (filteredThreads().length === 0) {
                <div class="empty-state list-empty">
                  <svg viewBox="0 0 24 24" width="34" height="34" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.42;"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
                  <div style="font-weight: 500;">{{ t('nav.noConversations', 'No conversations yet') }}</div>
                  <div class="muted" style="font-size: 12.5px;">
                    {{ t('nav.noConversationsHint', 'Create a group or discover teammates in Contacts.') }}
                  </div>
                </div>
              } @else {
                @for (row of filteredThreadRows(); track row.thread.id) {
                  <button
                    type="button"
                    role="listitem"
                    class="thread-item"
                    [attr.data-thread-id]="row.thread.id"
                    [class.active]="isThreadSelected(row.thread.id)"
                    [class.pinned]="row.thread.pinned"
                    (click)="openThread(row.thread.id)"
                  >
                    <div class="thread-avatar-wrap">
                      <kahla-thread-avatar
                        [iconUrl]="row.thread.iconUrl"
                        [name]="row.thread.name"
                        [isDirectMessage]="row.thread.isDirectMessage"
                        [hasCustomIcon]="!!row.thread.hasCustomIcon"
                        [memberAvatarUrls]="row.thread.memberAvatarUrls ?? []"
                        [size]="48"
                      />
                      @if (row.thread.unreadCount > 0) {
                        <span class="avatar-unread-badge" [class.muted]="row.thread.muted">
                          {{ row.thread.unreadCount > 99 ? '99+' : row.thread.unreadCount }}
                        </span>
                      }
                      @if (row.thread.isDirectMessage) {
                        <span
                          class="presence-dot"
                          [class.online]="store.isPeerOnline(row.thread)"
                          [title]="store.isPeerOnline(row.thread) ? t('presence.online', 'Online') : t('presence.offline', 'Offline')"
                          aria-hidden="true"
                        ></span>
                      }
                    </div>

                    <div class="thread-item-body">
                      <div class="thread-top">
                        <span class="thread-name truncate">
                          @if (row.thread.pinned) {
                            <span class="pin-icon" [title]="t('nav.pinned', 'Pinned')" [attr.aria-label]="t('nav.pinned', 'Pinned')">
                              <svg viewBox="0 0 24 24" width="12" height="12" fill="currentColor" aria-hidden="true"><path d="M16 3a1 1 0 0 1 .707 1.707L15 6.414V11l2.293 2.293A1 1 0 0 1 16.586 15H13v6a1 1 0 1 1-2 0v-6H7.414a1 1 0 0 1-.707-1.707L9 11V6.414L7.293 4.707A1 1 0 0 1 8 3h8z"/></svg>
                            </span>
                          }
                          {{ row.thread.name }}
                        </span>
                        <span class="thread-time">{{ row.shortTime }}</span>
                      </div>

                      <div class="thread-bottom">
                        <span class="thread-preview truncate">
                          @if (row.thread.lastMessagePreview) {
                            <span class="dir-arrow" [class.outgoing]="row.isMine">
                              {{ row.isMine ? '›' : '‹' }}
                            </span>
                            <span>{{ row.thread.lastMessagePreview }}</span>
                          } @else {
                            <span class="preview-empty">{{ t('nav.noMessagesYet', 'No messages yet. Start talking!') }}</span>
                          }
                        </span>

                        <div class="thread-badges">
                          @if (row.thread.muted) {
                            <span class="muted-icon" [title]="t('nav.muted', 'Muted')" [attr.aria-label]="t('nav.muted', 'Muted')">
                              <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M11 5 6 9H2v6h4l5 4V5Z"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/></svg>
                            </span>
                          }
                          @if (store.atMeThreads()[row.thread.id]) {
                            <span class="badge badge-at" [title]="t('nav.mentionedYou', 'Mentioned you')">&#64;</span>
                          }
                        </div>
                      </div>
                    </div>
                  </button>
                }
              }
            </div>
          } @else if (leftTab() === 'contacts') {
            <div class="contacts-hub">
              <div class="contacts-quick-bar" [attr.aria-label]="t('contacts.quickActionsAria', 'Contacts quick actions')">
                <a
                  id="btn-contacts-add-new"
                  class="quick-tile"
                  routerLink="/discover"
                  routerLinkActive="active-tile"
                >
                  <span class="quick-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg>
                  </span>
                  <span class="quick-label">{{ t('common.addNew', 'Add New') }}</span>
                </a>

                <button
                  type="button"
                  id="btn-contacts-new-group"
                  class="quick-tile"
                  (click)="openNewGroupModal()"
                >
                  <span class="quick-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
                  </span>
                  <span class="quick-label">{{ t('common.newGroup', 'New Group') }}</span>
                </button>

                <a
                  id="btn-contacts-blocked"
                  class="quick-tile"
                  routerLink="/blocks"
                  routerLinkActive="active-tile"
                >
                  <span class="quick-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="4.93" y1="4.93" x2="19.07" y2="19.07"/></svg>
                    @if (store.blocks().length > 0) {
                      <span class="quick-badge">{{ store.blocks().length > 99 ? '99+' : store.blocks().length }}</span>
                    }
                  </span>
                  <span class="quick-label">{{ t('contacts.blocked', 'Blocked') }}</span>
                </a>
              </div>

              <div class="left-search-row">
                <div class="search-box">
                  <svg class="search-icon" viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                  <input
                    id="contacts-filter-input"
                    class="search-input"
                    type="search"
                    [ngModel]="contactsFilterText()"
                    (ngModelChange)="contactsFilterText.set($event)"
                    [placeholder]="t('contacts.filterPlaceholder', 'Filter contacts & groups...')"
                    [attr.aria-label]="t('contacts.filterAria', 'Filter contacts and groups')"
                  />
                  @if (contactsFilterText()) {
                    <button
                      type="button"
                      class="search-clear"
                      [attr.aria-label]="t('contacts.clearFilter', 'Clear filter')"
                      (click)="contactsFilterText.set('')"
                    >
                      &times;
                    </button>
                  }
                </div>
              </div>

              <div class="contacts-subtabs" role="tablist" [attr.aria-label]="t('contacts.sectionsAria', 'Contacts sections')">
                <button
                  type="button"
                  id="tab-contacts-people"
                  role="tab"
                  class="contacts-subtab"
                  [class.active]="contactsSubTab() === 'people'"
                  [attr.aria-selected]="contactsSubTab() === 'people'"
                  (click)="contactsSubTab.set('people')"
                >
                  <span>{{ t('nav.contacts', 'Contacts') }}</span>
                  <span class="contacts-subtab-count">{{ filteredContacts().length }}</span>
                </button>
                <button
                  type="button"
                  id="tab-contacts-groups"
                  role="tab"
                  class="contacts-subtab"
                  [class.active]="contactsSubTab() === 'groups'"
                  [attr.aria-selected]="contactsSubTab() === 'groups'"
                  (click)="contactsSubTab.set('groups')"
                >
                  <span>{{ t('nav.groups', 'Groups') }}</span>
                  <span class="contacts-subtab-count">{{ filteredGroups().length }}</span>
                </button>
              </div>

              @if (contactsSubTab() === 'people') {
                <div class="thread-items" role="list">
                  @if (filteredContacts().length === 0) {
                    <div class="empty-state list-empty">
                      <svg viewBox="0 0 24 24" width="34" height="34" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.42;"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg>
                      <div style="font-weight: 500;">
                        {{ contactsFilterText().trim() ? t('contacts.noMatchingContacts', 'No matching contacts') : t('contacts.noContacts', 'No contacts yet') }}
                      </div>
                      <div class="muted" style="font-size: 12.5px;">
                        {{ contactsFilterText().trim() ? t('contacts.tryDirectory', 'Try searching the global directory.') : t('contacts.addTeammates', 'Add teammates to message them anytime.') }}
                      </div>
                      <a routerLink="/discover" class="btn btn-primary btn-sm" style="margin-top: 6px;">{{ t('contacts.findPeopleGroups', 'Find People & Groups') }}</a>
                    </div>
                  } @else {
                    @for (contact of filteredContacts(); track contact.user.id) {
                      <div
                        class="contact-item"
                        role="listitem"
                        [attr.data-contact-user-id]="contact.user.id"
                        [class.active]="isProfileSelected(contact.user.id)"
                        tabindex="0"
                        (click)="openUserProfile(contact.user.id)"
                        (keydown.enter)="openUserProfile(contact.user.id)"
                      >
                        <div class="contact-avatar-wrap">
                          <img [src]="contact.user.avatarUrl" [alt]="contact.user.displayName" class="contact-avatar" />
                          <span
                            class="presence-dot"
                            [class.online]="store.isUserOnline(contact.user.id, contact.user.isOnline)"
                            [title]="store.isUserOnline(contact.user.id, contact.user.isOnline) ? t('presence.online', 'Online') : t('presence.offline', 'Offline')"
                            aria-hidden="true"
                          ></span>
                        </div>
                        <div class="thread-item-body">
                          <div class="contact-name truncate">{{ contact.user.displayName }}</div>
                          <div class="contact-handle truncate">&#64;{{ contact.user.userName }}</div>
                        </div>
                        <button
                          type="button"
                          class="contact-msg-btn"
                          [title]="t('common.message', 'Message')"
                          [attr.aria-label]="t('contacts.messageContactAria', 'Message contact')"
                          (click)="messageContact($event, contact.user.id)"
                        >
                          <svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
                        </button>
                      </div>
                    }
                  }
                </div>
              } @else {
                <div class="thread-items" role="list">
                  @if (filteredGroups().length === 0) {
                    <div class="empty-state list-empty">
                      <svg viewBox="0 0 24 24" width="34" height="34" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.42;"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
                      <div style="font-weight: 500;">
                        {{ contactsFilterText().trim() ? t('contacts.noMatchingGroups', 'No matching groups') : t('contacts.noGroups', 'No groups yet') }}
                      </div>
                      <button type="button" class="btn btn-primary btn-sm" style="margin-top: 6px;" (click)="openNewGroupModal()">
                        {{ t('group.createBtn', 'Create Group') }}
                      </button>
                    </div>
                  } @else {
                    @for (group of filteredGroups(); track group.id) {
                      <button
                        type="button"
                        role="listitem"
                        class="contact-item"
                        [attr.data-group-thread-id]="group.id"
                        (click)="openThread(group.id)"
                      >
                        <kahla-thread-avatar
                          [iconUrl]="group.iconUrl"
                          [name]="group.name"
                          [isDirectMessage]="false"
                          [hasCustomIcon]="!!group.hasCustomIcon"
                          [memberAvatarUrls]="group.memberAvatarUrls ?? []"
                          [size]="44"
                        />
                        <div class="thread-item-body">
                          <div class="contact-name truncate">{{ group.name }}</div>
                          <div class="contact-handle">{{ t('common.membersCount', '{0} members', group.memberCount) }}</div>
                        </div>
                      </button>
                    }
                  }
                </div>
              }
            </div>
          } @else {
            <div class="me-hub">
              @if (store.session(); as me) {
                <div class="menu-group me-profile-group">
                  <a class="menu-row me-hero" routerLink="/settings">
                    <div class="me-avatar-wrap">
                      <img [src]="me.avatarUrl" [alt]="me.displayName" class="me-avatar" />
                      <span
                        class="presence-dot"
                        [class.online]="store.connectionState() === 'connected' && !store.preferences()?.enableHideMyOnlineStatus"
                        aria-hidden="true"
                      ></span>
                    </div>
                    <div class="menu-row-body">
                      <div class="me-name truncate">{{ me.displayName }}</div>
                      <div class="me-email truncate">{{ me.email }}</div>
                    </div>
                  </a>
                  @if (store.pwaInstallPrompt()) {
                    <button type="button" class="menu-row" (click)="installPwa()">
                      <span class="menu-icon" aria-hidden="true">
                        <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/></svg>
                      </span>
                      <span class="menu-row-title">{{ t('me.pinHome', 'Pin Kahla to home') }}</span>
                    </button>
                  }
                </div>
              }

              <div class="menu-group me-nav-group">
                <a class="menu-row" data-route="theme" routerLink="/theme" routerLinkActive="active-row">
                  <span class="menu-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M18.37 2.63 14 7l-1.59-1.59a2 2 0 0 0-2.82 0L8 7l9 9 1.59-1.59a2 2 0 0 0 0-2.82L17 10l4.37-4.37a2.12 2.12 0 1 0-3-3Z"/><path d="M9 8c-2 3-4 3.5-7 4l8 10c2-1 6-5 6-7"/><path d="M14.5 17.5 4.5 15"/></svg>
                  </span>
                  <span class="menu-row-title">{{ t('common.theme', 'Theme') }}</span>
                </a>

                <a class="menu-row" data-route="settings" routerLink="/settings" routerLinkActive="active-row">
                  <span class="menu-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 0 1 0 2.83 2 2 0 0 1-2.83 0l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-2 2 2 2 0 0 1-2-2v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 0 1-2.83 0 2 2 0 0 1 0-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1-2-2 2 2 0 0 1 2-2h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 0 1 0-2.83 2 2 0 0 1 2.83 0l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 2-2 2 2 0 0 1 2 2v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 0 1 2.83 0 2 2 0 0 1 0 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 2 2 2 2 0 0 1-2 2h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
                  </span>
                  <span class="menu-row-title">{{ t('me.settings', 'Settings') }}</span>
                </a>

                <a class="menu-row" data-route="about" routerLink="/about" routerLinkActive="active-row">
                  <span class="menu-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="2" width="20" height="8" rx="2" ry="2"/><rect x="2" y="14" width="20" height="8" rx="2" ry="2"/><line x1="6" y1="6" x2="6.01" y2="6"/><line x1="6" y1="18" x2="6.01" y2="18"/></svg>
                  </span>
                  <span class="menu-row-title">{{ t('me.about', 'About') }}</span>
                </a>

                @if (store.session()?.canAccessAdmin) {
                  <a class="menu-row" href="/Dashboard/Index">
                    <span class="menu-icon" aria-hidden="true">
                      <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
                    </span>
                    <span class="menu-row-title">{{ t('me.adminPanel', 'Admin Panel') }}</span>
                  </a>
                }
              </div>

              <form
                #signOutForm
                method="post"
                action="/Account/LogOff"
                class="me-signout-form"
                (submit)="onSignOut($event, signOutForm)"
              >
                <button type="submit" class="me-signout-btn">{{ t('me.signOut', 'Sign out') }}</button>
              </form>
            </div>
          }
        </div>

        <nav class="kahla-bottombar bottom-nav" [attr.aria-label]="t('nav.primaryAria', 'Primary navigation')">
          <a
            class="kahla-nav-link"
            data-route="conversations"
            href="#/conversations"
            [class.active]="leftTab() === 'kahla'"
            (click)="selectTab($event, 'kahla')"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="21" height="21" [attr.fill]="leftTab() === 'kahla' ? 'currentColor' : 'none'" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
              @if (store.totalUnreadCount() > 0) {
                <span class="nav-badge">{{ store.totalUnreadCount() > 99 ? '99+' : store.totalUnreadCount() }}</span>
              }
            </span>
            <span class="nav-label">Kahla</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="contacts"
            href="#/contacts"
            [class.active]="leftTab() === 'contacts'"
            (click)="selectTab($event, 'contacts')"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="21" height="21" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
            </span>
            <span class="nav-label">{{ t('nav.contacts', 'Contacts') }}</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="me"
            href="#/me"
            [class.active]="leftTab() === 'me'"
            (click)="selectTab($event, 'me')"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="21" height="21" [attr.fill]="leftTab() === 'me' ? 'currentColor' : 'none'" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>
            </span>
            <span class="nav-label">{{ t('nav.me', 'Me') }}</span>
          </a>
        </nav>
      </aside>

      <main class="right-pane">
        <router-outlet />
      </main>

      @if (store.toastMessage(); as toast) {
        <div id="kahla-toast" class="toast" role="status">{{ toast }}</div>
      }
    </div>

    @if (store.newGroupModalOpen()) {
      <div class="modal-backdrop" (click)="closeNewGroupModal()">
        <div class="modal-card" (click)="$event.stopPropagation()">
          <h3 style="margin: 0 0 14px; font-size: 17px;">{{ t('group.createTitle', 'Create New Group') }}</h3>
          <form (submit)="submitCreateGroup($event)">
            <label style="display: block; margin-bottom: 12px;">
              <div style="font-size: 12.5px; font-weight: 600; margin-bottom: 5px; color: var(--text-secondary);">
                {{ t('group.nameLabel', 'Group Name') }}
              </div>
              <input
                id="new-group-name-input"
                class="input"
                type="text"
                [(ngModel)]="newGroupName"
                name="newGroupName"
                maxlength="64"
                required
                [placeholder]="t('group.namePlaceholder', 'e.g. Engineering Team')"
              />
            </label>

            <label class="switch-row">
              <span>{{ t('group.directJoin', 'Anyone can join without an invite') }}</span>
              <input type="checkbox" [(ngModel)]="newGroupDirectJoin" name="newGroupDirectJoin" />
            </label>
            <label class="switch-row">
              <span>{{ t('group.searchable', 'Allow finding group in search') }}</span>
              <input type="checkbox" [(ngModel)]="newGroupSearchable" name="newGroupSearchable" />
            </label>
            <label class="switch-row">
              <span>{{ t('group.membersCanInvite', 'Members can invite others') }}</span>
              <input type="checkbox" [(ngModel)]="newGroupSoftInvite" name="newGroupSoftInvite" />
            </label>
            <label class="switch-row">
              <span>{{ t('group.membersCanSend', 'Allow members to send messages') }}</span>
              <input type="checkbox" [(ngModel)]="newGroupMembersSend" name="newGroupMembersSend" />
            </label>
            <label class="switch-row">
              <span>{{ t('group.membersCanList', 'Allow members to view member list') }}</span>
              <input type="checkbox" [(ngModel)]="newGroupMembersList" name="newGroupMembersList" />
            </label>

            <div class="modal-actions">
              <button type="button" class="btn" (click)="closeNewGroupModal()">{{ t('common.cancel', 'Cancel') }}</button>
              <button
                id="btn-create-group-submit"
                type="submit"
                class="btn btn-primary"
                [disabled]="creatingGroup() || !newGroupName.trim()"
              >
                {{ creatingGroup() ? t('group.creating', 'Creating...') : t('group.createBtn', 'Create Group') }}
              </button>
            </div>
          </form>
        </div>
      </div>
    }
  `,
  styles: [`
    .shell {
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .left-pane {
      position: relative;
      width: clamp(320px, 32vw, 400px);
      flex-shrink: 0;
      display: flex;
      flex-direction: column;
      height: 100%;
      background: var(--bg-app);
      border-right: none;
      z-index: 15;
      overflow: hidden;
    }

    .left-topbar {
      justify-content: center;
    }

    .conn-banner {
      position: absolute;
      top: calc(45px + env(safe-area-inset-top, 0px));
      left: 0;
      right: 0;
      height: 26px;
      display: flex;
      align-items: center;
      justify-content: center;
      gap: 7px;
      font-size: 12px;
      font-weight: 500;
      color: #ffffff;
      z-index: 19;
    }

    .conn-banner[data-state='connecting'] {
      background: rgba(217, 119, 6, 0.92);
    }

    .conn-banner[data-state='offline'] {
      background: rgba(220, 38, 38, 0.92);
    }

    .conn-spinner {
      width: 11px;
      height: 11px;
      border: 2px solid rgba(255, 255, 255, 0.35);
      border-top-color: #ffffff;
      border-radius: 50%;
      animation: kahla-spin 0.8s linear infinite;
    }

    @keyframes kahla-spin {
      to {
        transform: rotate(360deg);
      }
    }

    .left-scroll {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overflow-x: hidden;
      overscroll-behavior-y: contain;
      -webkit-overflow-scrolling: touch;
      padding: calc(45px + env(safe-area-inset-top, 0px)) 0 calc(54px + env(safe-area-inset-bottom, 0px));
      background: var(--bg-app);
    }

    .left-scroll.has-conn-banner {
      padding-top: calc(71px + env(safe-area-inset-top, 0px));
    }

    .left-search-row {
      padding: 10px 10px 8px;
      display: flex;
      align-items: center;
      gap: 8px;
      background: var(--bg-app);
    }

    .search-box {
      position: relative;
      flex: 1;
      min-width: 0;
      display: flex;
      align-items: center;
    }

    .search-icon {
      position: absolute;
      inset-inline-start: 11px;
      color: var(--text-muted);
      pointer-events: none;
    }

    .search-input {
      width: 100%;
      height: 36px;
      padding-block: 0;
      padding-inline: 33px 28px;
      border-radius: 6px;
      border: 1px solid var(--input-border);
      background: var(--input-bg);
      color: var(--text-primary);
      font-size: 13.5px;
      outline: none;
      box-shadow: inset 0 1px 2px rgba(0, 0, 0, 0.06);
      transition: border-color 0.15s ease, box-shadow 0.15s ease;
    }

    .search-input::placeholder {
      color: var(--text-muted);
    }

    .search-input:focus {
      border-color: var(--primary-3);
      box-shadow: 0 0 0 2px var(--accent-soft);
    }

    .search-clear {
      position: absolute;
      inset-inline-end: 6px;
      width: 20px;
      height: 20px;
      border: none;
      border-radius: 50%;
      background: transparent;
      color: var(--text-muted);
      font-size: 16px;
      line-height: 1;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .search-clear:hover {
      background: var(--bg-surface-hover);
      color: var(--text-primary);
    }

    .search-add-btn {
      width: 36px;
      height: 36px;
      flex-shrink: 0;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      border-radius: 6px;
      border: 1px solid var(--input-border);
      background: var(--bg-surface);
      color: var(--primary-2);
      transition: background 0.14s ease, border-color 0.14s ease, transform 0.1s ease;
    }

    .search-add-btn:hover {
      background: var(--bg-surface-hover);
      border-color: var(--primary-2);
    }

    .search-add-btn:active {
      transform: scale(0.95);
    }

    .thread-items {
      background: var(--bg-app);
    }

    .list-empty {
      padding: 52px 24px;
    }

    .thread-item {
      width: 100%;
      height: 68px;
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 0 14px;
      border: none;
      border-bottom: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      text-align: start;
      content-visibility: auto;
      contain-intrinsic-size: 68px;
      transition: background 0.12s ease;
    }

    .thread-item:first-child {
      border-top: 1px solid var(--border-subtle);
    }

    .thread-item:hover {
      background: var(--bg-surface-hover);
    }

    .thread-item.active {
      background: var(--bg-surface-active);
    }

    .thread-avatar-wrap {
      position: relative;
      flex-shrink: 0;
      width: 48px;
      height: 48px;
    }

    .thread-avatar {
      width: 48px;
      height: 48px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
    }

    .avatar-unread-badge {
      position: absolute;
      top: -3px;
      inset-inline-end: -3px;
      min-width: 18px;
      height: 18px;
      padding: 0 5px;
      border-radius: 999px;
      background: #e53935;
      color: #ffffff;
      font-size: 11px;
      font-weight: 700;
      line-height: 18px;
      text-align: center;
      box-shadow: 0 1px 3px rgba(0, 0, 0, 0.3);
    }

    .avatar-unread-badge.muted {
      background: #94a3b8;
    }

    .presence-dot {
      position: absolute;
      inset-inline-end: 0;
      bottom: 0;
      width: 10px;
      height: 10px;
      border-radius: 50%;
      background: #94a3b8;
      border: 2px solid var(--bg-surface);
    }

    .presence-dot.online {
      background: #4ade80;
    }

    .thread-item-body {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      gap: 4px;
    }

    .thread-top,
    .thread-bottom {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
    }

    .thread-name {
      font-size: 15px;
      font-weight: 500;
      color: var(--text-primary);
    }

    .thread-item.active .thread-name {
      font-weight: 600;
    }

    .pin-icon {
      display: inline-flex;
      vertical-align: -1px;
      margin-inline-end: 4px;
      color: var(--primary-2);
    }

    .thread-time {
      font-size: 11.5px;
      color: var(--text-muted);
      flex-shrink: 0;
    }

    .thread-preview {
      font-size: 13px;
      color: var(--text-muted);
      min-width: 0;
    }

    .dir-arrow {
      font-weight: 700;
      margin-inline-end: 4px;
      color: var(--primary-2);
    }

    .dir-arrow.outgoing {
      color: var(--text-muted);
    }

    .preview-empty {
      font-style: italic;
      opacity: 0.78;
    }

    .thread-badges {
      display: inline-flex;
      align-items: center;
      gap: 5px;
      flex-shrink: 0;
    }

    .muted-icon {
      display: inline-flex;
      color: var(--text-muted);
      opacity: 0.75;
    }

    /* Classic Kahla Contacts Hub */
    .contacts-hub {
      padding-bottom: 16px;
    }

    .contacts-quick-bar {
      display: flex;
      background: var(--bg-surface);
      border-bottom: 1px solid var(--border-subtle);
    }

    .quick-tile {
      flex: 1;
      height: 76px;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 6px;
      border: none;
      border-inline-end: 1px solid var(--border-subtle);
      background: transparent;
      color: var(--primary-2);
      transition: background 0.12s ease, color 0.12s ease;
    }

    .quick-tile:last-child {
      border-inline-end: none;
    }

    .quick-tile:hover {
      background: var(--bg-surface-hover);
    }

    .quick-tile.active-tile {
      background: var(--bg-surface-active);
      color: var(--primary-3);
    }

    .quick-icon {
      position: relative;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .quick-badge {
      position: absolute;
      top: -6px;
      inset-inline-end: -12px;
      min-width: 16px;
      height: 16px;
      padding: 0 4px;
      border-radius: 999px;
      background: var(--danger);
      color: #ffffff;
      font-size: 10px;
      font-weight: 700;
      line-height: 16px;
      text-align: center;
    }

    .quick-label {
      font-size: 12px;
      font-weight: 500;
      color: var(--text-primary);
    }

    .contacts-subtabs {
      display: flex;
      background: var(--bg-surface);
      border-top: 1px solid var(--border-subtle);
      border-bottom: 1px solid var(--border-subtle);
    }

    .contacts-subtab {
      flex: 1;
      height: 40px;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 6px;
      border: none;
      border-bottom: 2px solid transparent;
      background: transparent;
      color: var(--text-muted);
      font-size: 13px;
      font-weight: 500;
      transition: color 0.14s ease, border-color 0.14s ease, background 0.14s ease;
    }

    .contacts-subtab:hover {
      background: var(--bg-surface-hover);
      color: var(--text-primary);
    }

    .contacts-subtab.active {
      color: var(--primary-3);
      border-bottom-color: var(--primary-3);
      font-weight: 600;
    }

    .contacts-subtab-count {
      font-size: 11.5px;
      opacity: 0.78;
    }

    .contact-item {
      width: 100%;
      height: 62px;
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 0 14px;
      border: none;
      border-bottom: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      text-align: start;
      cursor: pointer;
      transition: background 0.12s ease;
    }

    .contact-item:hover {
      background: var(--bg-surface-hover);
    }

    .contact-item.active {
      background: var(--bg-surface-active);
    }

    .contact-avatar-wrap {
      position: relative;
      width: 44px;
      height: 44px;
      flex-shrink: 0;
    }

    .contact-avatar {
      width: 44px;
      height: 44px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
    }

    .contact-name {
      font-size: 14.5px;
      font-weight: 500;
      color: var(--text-primary);
    }

    .contact-handle {
      font-size: 12.5px;
      color: var(--text-muted);
    }

    .contact-msg-btn {
      width: 34px;
      height: 34px;
      flex-shrink: 0;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      border: none;
      border-radius: 50%;
      background: transparent;
      color: var(--primary-2);
      transition: background 0.12s ease;
    }

    .contact-msg-btn:hover {
      background: var(--accent-soft);
      color: var(--primary-3);
    }

    /* Classic Kahla Me Hub */
    .me-hub {
      padding-bottom: 24px;
    }

    .me-profile-group {
      margin-top: 0;
      margin-bottom: 20px;
      border-top: none;
    }

    .me-hero {
      padding: 14px 18px;
      gap: 14px;
      min-height: 82px;
    }

    .me-avatar-wrap {
      position: relative;
      width: 56px;
      height: 56px;
      flex-shrink: 0;
    }

    .me-avatar {
      width: 56px;
      height: 56px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
    }

    .me-name {
      font-size: 16.5px;
      font-weight: 600;
      color: var(--text-primary);
    }

    .me-email {
      font-size: 12.5px;
      color: var(--text-muted);
      margin-top: 2px;
    }

    .me-nav-group {
      margin-bottom: 20px;
    }

    .me-signout-form {
      margin: 20px 14px 16px;
    }

    .me-signout-btn {
      width: 100%;
      height: 42px;
      border: none;
      border-radius: 6px;
      background: #df534e;
      color: #ffffff;
      font-size: 14.5px;
      font-weight: 500;
      box-shadow: 0 1px 4px rgba(0, 0, 0, 0.16);
      transition: background 0.15s ease, transform 0.1s ease;
    }

    .me-signout-btn:hover {
      background: #cf443f;
    }

    .me-signout-btn:active {
      transform: scale(0.99);
    }

    /* Floating 54px bottom 3-tab navigation */
    .bottom-nav {
      position: absolute;
      left: 0;
      right: 0;
      bottom: 0;
      justify-content: space-around;
      padding-left: 4px;
      padding-right: 4px;
    }

    .kahla-nav-link {
      flex: 1;
      height: 100%;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 2px;
      color: var(--text-muted);
      font-size: 11.5px;
      font-weight: 500;
      transition: color 0.14s ease, background 0.14s ease;
    }

    .kahla-nav-link:hover {
      color: var(--primary-1);
      background: rgba(148, 163, 184, 0.08);
    }

    .kahla-nav-link.active {
      color: var(--primary-2);
    }

    .nav-icon {
      position: relative;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .nav-badge {
      position: absolute;
      top: -5px;
      inset-inline-end: -11px;
      min-width: 17px;
      height: 17px;
      padding: 0 4px;
      border-radius: 999px;
      background: #e53935;
      color: #ffffff;
      font-size: 10px;
      font-weight: 700;
      line-height: 17px;
      text-align: center;
    }

    .right-pane {
      flex: 1;
      min-width: 0;
      height: 100%;
      overflow: hidden;
      display: flex;
      flex-direction: column;
      background: var(--bg-app);
      box-shadow: var(--pane-divider-shadow);
      z-index: 16;
    }

    .modal-actions {
      margin-top: 16px;
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }

    .toast {
      position: fixed;
      top: calc(54px + env(safe-area-inset-top, 0px));
      inset-inline-end: 20px;
      max-width: min(360px, calc(100vw - 32px));
      padding: 10px 16px;
      border-radius: 10px;
      background: rgba(15, 23, 42, 0.92);
      color: #f8fafc;
      font-size: 13px;
      box-shadow: var(--shadow-md);
      backdrop-filter: blur(8px);
      z-index: 2000;
    }

    @media (max-width: 768px) {
      .shell {
        position: fixed;
        top: var(--app-offset-top, 0px);
        left: 0;
        right: 0;
        height: var(--app-height, 100dvh);
        flex-direction: column;
      }

      .search-input {
        font-size: 16px;
      }

      .left-pane {
        order: 2;
        width: 100%;
        box-shadow: none;
      }

      .right-pane {
        order: 1;
        flex: 1;
        width: 100%;
        box-shadow: none;
      }

      .shell[data-mobile-view='list'] .left-pane {
        flex: 1;
        height: 100%;
      }

      .shell[data-mobile-view='list'] .right-pane {
        display: none;
      }

      .shell[data-mobile-view='chat'] .left-pane,
      .shell[data-mobile-view='detail'] .left-pane {
        display: none;
      }

      .shell[data-mobile-view='chat'] .right-pane,
      .shell[data-mobile-view='detail'] .right-pane {
        flex: 1;
        height: 100%;
      }

      .toast {
        top: calc(52px + env(safe-area-inset-top, 0px));
        inset-inline-end: 12px;
      }
    }
  `]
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
  readonly creatingGroup = signal(false);

  newGroupName = '';
  newGroupDirectJoin = false;
  newGroupSearchable = true;
  newGroupSoftInvite = true;
  newGroupMembersSend = true;
  newGroupMembersList = true;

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
    this.newGroupName = '';
    this.newGroupDirectJoin = false;
    this.newGroupSearchable = true;
    this.newGroupSoftInvite = true;
    this.newGroupMembersSend = true;
    this.newGroupMembersList = true;
    this.store.newGroupModalOpen.set(true);
  }

  closeNewGroupModal(): void {
    this.store.newGroupModalOpen.set(false);
  }

  async submitCreateGroup(event: Event): Promise<void> {
    event.preventDefault();
    const name = this.newGroupName.trim();
    if (!name) return;

    this.creatingGroup.set(true);
    try {
      const created = await this.api.createGroup({
        name,
        allowDirectJoinWithoutInvitation: this.newGroupDirectJoin,
        allowSearchByName: this.newGroupSearchable,
        allowMemberSoftInvitation: this.newGroupSoftInvite,
        allowMembersSendMessages: this.newGroupMembersSend,
        allowMembersEnlistAllMembers: this.newGroupMembersList
      });
      this.store.newGroupModalOpen.set(false);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', created.id]);
    } catch {
      this.store.showToast(t('group.createFailed', 'Failed to create group. Group creation may be disabled by server policy.'));
    } finally {
      this.creatingGroup.set(false);
    }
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

  async onSignOut(event: Event, form: HTMLFormElement): Promise<void> {
    event.preventDefault();
    try {
      await this.store.prepareSignOut();
    } finally {
      form.submit();
    }
  }
}
