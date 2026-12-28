import { Routes } from '@angular/router';
import { ConversationsPageComponent } from './features/conversations/conversations-page.component';
import { DiscoverPageComponent } from './features/contacts/discover-page.component';
import { BlocksPageComponent } from './features/contacts/blocks-page.component';
import { UserProfilePageComponent } from './features/contacts/user-profile-page.component';
import { InviteLandingPageComponent } from './features/contacts/invite-landing-page.component';
import { SettingsPageComponent } from './features/settings/settings-page.component';
import { AboutPageComponent } from './features/about/about-page.component';
import { ThemePageComponent } from './features/theme/theme-page.component';
import { SharePageComponent } from './features/share/share-page.component';

export const routes: Routes = [
  { path: '', redirectTo: 'conversations', pathMatch: 'full' },
  { path: 'conversations', component: ConversationsPageComponent },
  { path: 'conversations/:threadId', component: ConversationsPageComponent },
  { path: 'contacts', component: ConversationsPageComponent },
  { path: 'discover', component: DiscoverPageComponent },
  { path: 'blocks', component: BlocksPageComponent },
  { path: 'user/:userId', component: UserProfilePageComponent },
  { path: 'invite', component: InviteLandingPageComponent },
  { path: 'me', component: ConversationsPageComponent },
  { path: 'theme', component: ThemePageComponent },
  { path: 'settings', component: SettingsPageComponent },
  { path: 'about', component: AboutPageComponent },
  { path: 'share', component: SharePageComponent },
  { path: '**', redirectTo: 'conversations' }
];
