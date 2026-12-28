import { Routes } from '@angular/router';
import { ConversationsPageComponent } from './features/conversations/conversations-page.component';

export const routes: Routes = [
  { path: '', redirectTo: 'conversations', pathMatch: 'full' },
  { path: 'conversations', component: ConversationsPageComponent },
  { path: 'conversations/:threadId', component: ConversationsPageComponent },
  { path: 'contacts', component: ConversationsPageComponent },
  {
    path: 'discover',
    loadComponent: () => import('./features/contacts/discover-page.component').then((m) => m.DiscoverPageComponent)
  },
  {
    path: 'blocks',
    loadComponent: () => import('./features/contacts/blocks-page.component').then((m) => m.BlocksPageComponent)
  },
  {
    path: 'user/:userId',
    loadComponent: () => import('./features/contacts/user-profile-page.component').then((m) => m.UserProfilePageComponent)
  },
  {
    path: 'invite',
    loadComponent: () => import('./features/contacts/invite-landing-page.component').then((m) => m.InviteLandingPageComponent)
  },
  { path: 'me', component: ConversationsPageComponent },
  {
    path: 'theme',
    loadComponent: () => import('./features/theme/theme-page.component').then((m) => m.ThemePageComponent)
  },
  {
    path: 'settings',
    loadComponent: () => import('./features/settings/settings-page.component').then((m) => m.SettingsPageComponent)
  },
  {
    path: 'about',
    loadComponent: () => import('./features/about/about-page.component').then((m) => m.AboutPageComponent)
  },
  {
    path: 'share',
    loadComponent: () => import('./features/share/share-page.component').then((m) => m.SharePageComponent)
  },
  { path: '**', redirectTo: 'conversations' }
];
