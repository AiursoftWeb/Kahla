import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom, map } from 'rxjs';
import {
  AiurCollection,
  AiurResponse,
  AiurValue,
  BlockView,
  ContactView,
  CopyChatAttachmentResponse,
  CreateSoftInviteResponse,
  DeviceView,
  FilesUploadResult,
  PushMessageCommitInput,
  SearchResponse,
  SendMessageResponse,
  SessionMe,
  SignChatDownloadsResponse,
  SoftInvitePreviewResponse,
  StorageUploadTokenResponse,
  TestPushResponse,
  ThreadDetail,
  ThreadMember,
  ThreadMessagesResponse,
  ThreadSummary,
  UserPreferences,
  UserProfileResponse,
  UserThreadRole,
  VapidPublicKeyResponse
} from '../models/api.models';

/**
 * Recursively normalizes PascalCase keys returned by ASP.NET Core DefaultContractResolver
 * into camelCase while preserving camelCase keys from SessionApiController / WebSockets.
 */
function camelizeKeys<T>(input: unknown): T {
  if (Array.isArray(input)) {
    return input.map((item) => camelizeKeys(item)) as unknown as T;
  }
  if (input !== null && typeof input === 'object') {
    const out: Record<string, unknown> = {};
    for (const [k, v] of Object.entries(input as Record<string, unknown>)) {
      const camel = k.length > 0 ? k[0].toLowerCase() + k.slice(1) : k;
      out[camel] = camelizeKeys(v);
    }
    return out as T;
  }
  return input as T;
}

@Injectable({ providedIn: 'root' })
export class KahlaApiService {
  private readonly http = inject(HttpClient);

  private get<T>(url: string): Promise<T> {
    return firstValueFrom(this.http.get<unknown>(url).pipe(map((r) => camelizeKeys<T>(r))));
  }

  private post<T>(url: string, body: unknown = {}): Promise<T> {
    return firstValueFrom(this.http.post<unknown>(url, body).pipe(map((r) => camelizeKeys<T>(r))));
  }

  private put<T>(url: string, body: unknown): Promise<T> {
    return firstValueFrom(this.http.put<unknown>(url, body).pipe(map((r) => camelizeKeys<T>(r))));
  }

  private del<T>(url: string): Promise<T> {
    return firstValueFrom(this.http.delete<unknown>(url).pipe(map((r) => camelizeKeys<T>(r))));
  }

  // Session & preferences
  getMe(): Promise<SessionMe> {
    return this.get<SessionMe>('/api/session/me');
  }

  acceptLegalTerms(version: string): Promise<AiurResponse> {
    return this.post<AiurResponse>('/api/session/accept-legal-terms', {
      version,
      confirmedAge18AndTerms: true
    });
  }

  getPreferences(): Promise<UserPreferences> {
    return this.get<UserPreferences>('/api/session/preferences');
  }

  updatePreferences(payload: {
    bio?: string;
    avatarRelativePath?: string;
    themeId?: number;
    allowHardInvitation?: boolean;
    allowSearchByName?: boolean;
    enableEmailNotification?: boolean;
    enableEnterToSendMessage?: boolean;
    enableHideMyOnlineStatus?: boolean;
  }): Promise<AiurResponse> {
    return this.put<AiurResponse>('/api/session/preferences', payload);
  }

  // Threads
  getMyThreads(): Promise<AiurCollection<ThreadSummary>> {
    return this.get<AiurCollection<ThreadSummary>>('/api/threads');
  }

  getThreadDetails(threadId: number): Promise<ThreadDetail> {
    return this.get<ThreadDetail>(`/api/threads/${threadId}`);
  }

  getThreadMembers(threadId: number): Promise<AiurCollection<ThreadMember>> {
    return this.get<AiurCollection<ThreadMember>>(`/api/threads/${threadId}/members`);
  }

  createOrGetDirect(targetUserId: string): Promise<ThreadDetail> {
    return this.post<ThreadDetail>(`/api/threads/direct/${encodeURIComponent(targetUserId)}`);
  }

  createGroup(payload: {
    name: string;
    allowDirectJoinWithoutInvitation: boolean;
    allowSearchByName: boolean;
    allowMemberSoftInvitation: boolean;
    allowMembersSendMessages: boolean;
    allowMembersEnlistAllMembers: boolean;
  }): Promise<ThreadDetail> {
    return this.post<ThreadDetail>('/api/threads/group', payload);
  }

  updateThread(
    threadId: number,
    payload: {
      name?: string;
      iconFilePath?: string;
      allowDirectJoinWithoutInvitation?: boolean;
      allowSearchByName?: boolean;
      allowMemberSoftInvitation?: boolean;
      allowMembersSendMessages?: boolean;
      allowMembersEnlistAllMembers?: boolean;
    }
  ): Promise<ThreadDetail> {
    return this.put<ThreadDetail>(`/api/threads/${threadId}`, payload);
  }

  updateMyThreadState(
    threadId: number,
    payload: { muted?: boolean; pinned?: boolean; readMessageIndex?: number }
  ): Promise<AiurResponse> {
    return this.put<AiurResponse>(`/api/threads/${threadId}/me`, payload);
  }

  joinPublicThread(threadId: number): Promise<AiurResponse> {
    return this.post<AiurResponse>(`/api/threads/${threadId}/join`);
  }

  leaveThread(threadId: number): Promise<AiurResponse> {
    return this.post<AiurResponse>(`/api/threads/${threadId}/leave`);
  }

  kickMember(threadId: number, targetUserId: string): Promise<AiurResponse> {
    return this.del<AiurResponse>(`/api/threads/${threadId}/members/${encodeURIComponent(targetUserId)}`);
  }

  setMemberRole(threadId: number, targetUserId: string, role: UserThreadRole): Promise<AiurResponse> {
    return this.put<AiurResponse>(`/api/threads/${threadId}/members/${encodeURIComponent(targetUserId)}/role`, { role });
  }

  transferOwner(threadId: number, targetUserId: string): Promise<AiurResponse> {
    return this.post<AiurResponse>(`/api/threads/${threadId}/transfer-owner/${encodeURIComponent(targetUserId)}`);
  }

  dissolveThread(threadId: number): Promise<AiurResponse> {
    return this.del<AiurResponse>(`/api/threads/${threadId}`);
  }

  // Stateless Soft Invites
  createSoftInvite(threadId: number, invitedUserId: string): Promise<CreateSoftInviteResponse> {
    return this.post<CreateSoftInviteResponse>(`/api/threads/${threadId}/soft-invite`, { invitedUserId });
  }

  inspectSoftInvite(token: string): Promise<SoftInvitePreviewResponse> {
    return this.post<SoftInvitePreviewResponse>('/api/threads/soft-invite/inspect', { token });
  }

  completeSoftInvite(token: string): Promise<ThreadDetail> {
    return this.post<ThreadDetail>('/api/threads/soft-invite/complete', { token });
  }

  // Messages
  getMessagesRange(threadId: number, start: number, take = 50): Promise<ThreadMessagesResponse> {
    return this.get<ThreadMessagesResponse>(`/api/messages/${threadId}?start=${start}&take=${take}`);
  }

  getMessagesTail(threadId: number, take = 50): Promise<ThreadMessagesResponse> {
    return this.get<ThreadMessagesResponse>(`/api/messages/${threadId}/tail?take=${take}`);
  }

  sendMessages(threadId: number, commits: PushMessageCommitInput[]): Promise<SendMessageResponse> {
    return this.post<SendMessageResponse>(`/api/messages/${threadId}`, { commits });
  }

  // Contacts, Blocks, Search
  getContacts(): Promise<AiurCollection<ContactView>> {
    return this.get<AiurCollection<ContactView>>('/api/contacts');
  }

  addContact(targetUserId: string): Promise<AiurResponse> {
    return this.post<AiurResponse>(`/api/contacts/${encodeURIComponent(targetUserId)}`);
  }

  removeContact(targetUserId: string): Promise<AiurResponse> {
    return this.del<AiurResponse>(`/api/contacts/${encodeURIComponent(targetUserId)}`);
  }

  getBlocks(): Promise<AiurCollection<BlockView>> {
    return this.get<AiurCollection<BlockView>>('/api/blocks');
  }

  addBlock(targetUserId: string): Promise<AiurResponse> {
    return this.post<AiurResponse>(`/api/blocks/${encodeURIComponent(targetUserId)}`);
  }

  removeBlock(targetUserId: string): Promise<AiurResponse> {
    return this.del<AiurResponse>(`/api/blocks/${encodeURIComponent(targetUserId)}`);
  }

  search(query: string): Promise<SearchResponse> {
    return this.get<SearchResponse>(`/api/search?query=${encodeURIComponent(query)}`);
  }

  getUserProfile(userId: string): Promise<UserProfileResponse> {
    return this.get<UserProfileResponse>(`/api/users/${encodeURIComponent(userId)}`);
  }

  // Storage & Media
  getAvatarUploadToken(): Promise<StorageUploadTokenResponse> {
    return this.post<StorageUploadTokenResponse>('/api/storage/avatar/upload-token');
  }

  getThreadIconUploadToken(threadId: number): Promise<StorageUploadTokenResponse> {
    return this.post<StorageUploadTokenResponse>(`/api/storage/threads/${threadId}/icon-upload-token`);
  }

  getChatUploadToken(
    threadId: number,
    kind?: 'image' | 'audio' | 'voice' | 'video' | 'file'
  ): Promise<StorageUploadTokenResponse> {
    const query = kind ? `?kind=${encodeURIComponent(kind)}` : '';
    return this.post<StorageUploadTokenResponse>(`/api/storage/threads/${threadId}/upload-token${query}`);
  }

  signChatDownloads(threadId: number, paths: string[]): Promise<SignChatDownloadsResponse> {
    return this.post<SignChatDownloadsResponse>(`/api/storage/threads/${threadId}/sign-download`, { paths });
  }

  copyChatAttachment(
    targetThreadId: number,
    sourceThreadId: number,
    sourcePath: string
  ): Promise<CopyChatAttachmentResponse> {
    return this.post<CopyChatAttachmentResponse>(`/api/storage/threads/${targetThreadId}/copy-from`, {
      sourceThreadId,
      sourcePath
    });
  }

  uploadFileToGrant(uploadUrl: string, file: File): Promise<FilesUploadResult> {
    const form = new FormData();
    form.append('file', file, file.name);
    return firstValueFrom(this.http.post<unknown>(uploadUrl, form).pipe(map((r) => camelizeKeys<FilesUploadResult>(r))));
  }

  // Devices & Push
  getVapidPublicKey(): Promise<VapidPublicKeyResponse> {
    return this.get<VapidPublicKeyResponse>('/api/devices/vapid-public-key');
  }

  getDevices(): Promise<AiurCollection<DeviceView>> {
    return this.get<AiurCollection<DeviceView>>('/api/devices');
  }

  registerDevice(payload: {
    name: string;
    pushEndpoint: string;
    pushP256Dh: string;
    pushAuth: string;
  }): Promise<AiurValue<number>> {
    return this.post<AiurValue<number>>('/api/devices', payload);
  }

  deleteDevice(deviceId: number): Promise<AiurResponse> {
    return this.del<AiurResponse>(`/api/devices/${deviceId}`);
  }

  sendTestPush(): Promise<TestPushResponse> {
    return this.post<TestPushResponse>('/api/devices/test-push');
  }

  createReport(payload: { targetUserId: string; targetThreadId?: number; reason: string }): Promise<AiurResponse> {
    return this.post<AiurResponse>('/api/reports', payload);
  }
}
