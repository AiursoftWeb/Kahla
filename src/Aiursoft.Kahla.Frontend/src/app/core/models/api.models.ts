export interface AiurResponse {
  code: number;
  message: string;
}

export interface AiurCollection<T> extends AiurResponse {
  items: T[];
}

export interface AiurValue<T> extends AiurResponse {
  value: T;
}

export interface SupportedCulture {
  code: string;
  name: string;
}

export interface SessionMe {
  id: string;
  userName: string;
  displayName: string;
  email: string;
  bio: string | null;
  avatarUrl: string;
  canAccessAdmin: boolean;
  authProvider: string;
  projectName: string;
  culture?: string;
  csrfToken?: string;
  acceptedLegalTermsVersion?: string | null;
  requiredLegalTermsVersion?: string;
  supportedCultures?: SupportedCulture[];
}

export interface UserPublicView {
  id: string;
  userName: string;
  displayName: string;
  bio: string | null;
  avatarRelativePath: string;
  avatarUrl: string;
  creationTime: string;
  isOnline?: boolean;
}

export interface UserPreferences extends AiurResponse {
  bio: string | null;
  themeId: number;
  allowHardInvitation: boolean;
  allowSearchByName: boolean;
  enableEmailNotification: boolean;
  enableEnterToSendMessage: boolean;
  enableHideMyOnlineStatus: boolean;
}

export interface CommonThreadView {
  id: number;
  name: string;
  iconUrl: string;
  hasCustomIcon: boolean;
  memberAvatarUrls: string[];
  memberCount: number;
}

export interface UserProfileResponse extends AiurResponse {
  user: UserPublicView;
  isKnownContact: boolean;
  isBlockedByMe: boolean;
  hasBlockedMe: boolean;
  allowHardInvitation: boolean;
  directThreadId: number | null;
  commonGroups: CommonThreadView[];
}

export const USER_THREAD_ROLE = {
  Admin: 0,
  Member: 1
} as const;

export type UserThreadRole = (typeof USER_THREAD_ROLE)[keyof typeof USER_THREAD_ROLE];

export interface ThreadSummary {
  id: number;
  name: string;
  iconFilePath: string;
  iconUrl: string;
  hasCustomIcon?: boolean;
  memberAvatarUrls?: string[];
  isDirectMessage: boolean;
  ownerUserId: string | null;
  allowMemberSoftInvitation?: boolean;
  myRole: UserThreadRole;
  muted: boolean;
  pinned: boolean;
  banned: boolean;
  readMessageIndex: number;
  totalMessageCount: number;
  unreadCount: number;
  lastMessagePreview: string | null;
  lastMessageTime: string | null;
  lastMessageSenderId: string | null;
  memberCount: number;
  createTime: string;
  peerUser: UserPublicView | null;
}

export interface ThreadDetail extends AiurResponse {
  id: number;
  name: string;
  iconFilePath: string;
  iconUrl: string;
  hasCustomIcon?: boolean;
  memberAvatarUrls?: string[];
  isDirectMessage: boolean;
  ownerUserId: string | null;
  allowDirectJoinWithoutInvitation: boolean;
  allowSearchByName: boolean;
  allowMemberSoftInvitation: boolean;
  allowMembersSendMessages: boolean;
  allowMembersEnlistAllMembers: boolean;
  myRole: UserThreadRole;
  muted: boolean;
  pinned: boolean;
  banned: boolean;
  readMessageIndex: number;
  totalMessageCount: number;
  unreadCount: number;
  memberCount: number;
  createTime: string;
  peerUser: UserPublicView | null;
}

export interface ThreadMember {
  user: UserPublicView;
  role: UserThreadRole;
  isOwner: boolean;
  banned: boolean;
  joinTime: string;
}

export interface ThreadPublicView {
  id: number;
  name: string;
  iconFilePath: string;
  iconUrl: string;
  allowDirectJoinWithoutInvitation: boolean;
  memberCount: number;
  createTime: string;
  joined: boolean;
}

export interface ChatMessageCommit {
  id: string;
  offset: number;
  threadId: number;
  senderId: string;
  senderDisplayName: string;
  senderAvatarUrl: string;
  senderDeleted?: boolean;
  content: string;
  preview: string;
  ats: string[];
  flags: number;
  sendTime: string;
}

export interface OutboxCommit {
  id: string;
  threadId: number;
  content: string;
  preview: string;
  ats: string[];
  flags: number;
  createdAt: string;
  status: 'pending' | 'sending' | 'failed';
  errorMessage?: string;
}

export interface ThreadMessagesResponse extends AiurResponse {
  threadId: number;
  totalCount: number;
  startOffset: number;
  messages: ChatMessageCommit[];
}

export interface SendMessageResponse extends AiurResponse {
  threadId: number;
  startOffset: number;
  totalCount: number;
  messages: ChatMessageCommit[];
}

export interface PushMessageCommitInput {
  id?: string;
  content: string;
  preview?: string;
  ats?: string[];
  flags?: number;
}

export interface WsClientFrame {
  type: 'subscribe' | 'unsubscribe' | 'push' | 'mark_read' | 'typing' | 'ping';
  threadId?: number;
  start?: number;
  take?: number;
  readMessageIndex?: number;
  commits?: PushMessageCommitInput[];
}

export interface WsServerFrame {
  type: 'subscribed' | 'unsubscribed' | 'messages' | 'thread_updated' | 'thread_dissolved' | 'read_updated' | 'presence' | 'typing' | 'pong' | 'error';
  threadId?: number;
  totalCount?: number;
  startOffset?: number;
  readMessageIndex?: number;
  unreadCount?: number;
  messages?: ChatMessageCommit[];
  lastMessagePreview?: string;
  lastMessageTime?: string;
  senderId?: string;
  userId?: string;
  isOnline?: boolean;
  displayName?: string;
  atMe?: boolean;
  errorCode?: string;
  message?: string;
}

export interface ContactView {
  user: UserPublicView;
  addTime: string;
}

export interface BlockView {
  user: UserPublicView;
  addTime: string;
}

export interface SearchResponse extends AiurResponse {
  users: UserPublicView[];
  threads: ThreadPublicView[];
}

export interface CreateSoftInviteResponse extends AiurResponse {
  token: string;
  threadId: number;
  threadName: string;
  threadIconUrl: string;
  memberCount?: number;
  inviterId: string;
  inviterDisplayName?: string;
  invitedUserId: string;
  canSendDirectMessage?: boolean;
  expireTime: string;
}

export interface SoftInvitePreviewResponse extends AiurResponse {
  threadId: number;
  threadName: string;
  threadIconUrl: string;
  memberCount: number;
  inviter: UserPublicView;
  expireTime: string;
  alreadyJoined: boolean;
}

export interface StorageUploadTokenResponse extends AiurResponse {
  uploadUrl: string;
  subfolder: string;
  isVault: boolean;
  maxSizeInMb: number;
  expireTime: string;
}

export interface SignedAttachmentUrl {
  path: string;
  url: string;
  expired?: boolean;
}

export interface SignChatDownloadsResponse extends AiurResponse {
  threadId: number;
  expireTime: string;
  items: SignedAttachmentUrl[];
}

export interface DeviceView {
  id: number;
  name: string;
  ipAddress: string;
  addTime: string;
}

export interface VapidPublicKeyResponse extends AiurResponse {
  publicKey: string;
}

export interface TestPushResponse extends AiurResponse {
  attempted: number;
  delivered: number;
  pruned: number;
}

export interface CopyChatAttachmentResponse extends AiurResponse {
  targetThreadId: number;
  path: string;
}

export interface FilesUploadResult {
  path: string;
  internetPath: string;
}
