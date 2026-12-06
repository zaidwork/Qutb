export type UserRole = 'admin' | 'client' | 'team_member';

export interface Profile {
  id: string;
  email: string;
  full_name: string;
  role: UserRole;
  linked_entity_id: string | null;
  is_active: boolean;
  must_change_password: boolean;
  created_at: string;
}

export interface ClientRow {
  id: string;
  full_name: string;
  company_name: string;
  phone: string;
  email: string;
  address: string;
  notes: string;
}

export interface TeamMemberRow {
  id: string;
  full_name: string;
  username: string;
  role_type: number;
  custom_role_key?: string;
  custom_role_title?: string;
  phone: string;
  email: string;
  monthly_rate_or_salary: number;
  is_active: boolean;
}

export interface AgencyCustomExtensionRow {
  id: string;
  extension_type: string;
  key: string;
  display_title: string;
  payload_json: string;
  is_enabled: boolean;
  updated_at?: string;
}

export interface EntityCustomValueRow {
  id: string;
  entity_type: string;
  entity_id: string;
  field_key: string;
  field_value: string;
  updated_at?: string;
}

export interface CustomRoleMeta {
  key: string;
  titleAr: string;
  titleEn: string;
  colorHex: string;
  icon: string;
  defaultMonthlySalary: number;
  isEnabled: boolean;
}

export interface CustomFieldMeta {
  key: string;
  label: string;
  entityType: string;
  fieldType: string;
  showInCard: boolean;
  isEnabled: boolean;
}

export interface ContractRow {
  id: string;
  contract_number: string;
  title: string;
  client_id: string;
  total_amount: number;
  start_date: string;
  delivery_deadline: string;
  status: number;
  project_scope: string;
  terms_and_conditions: string;
  tracking_token: string;
  is_retainer?: boolean;
  billing_day?: number;
  next_billing_date?: string | null;
  client_signed_name?: string;
  client_signed_at?: string | null;
  client_signature_code?: string;
}

export interface TaskItemRow {
  id: string;
  title: string;
  description: string;
  contract_id: string | null;
  assigned_to_user_id: string;
  deadline: string;
  estimated_hours: number;
  actual_hours_spent: number;
  progress_percentage: number;
  status: number;
  priority: number;
  deliverable_link_or_notes: string;
  max_free_revisions: number;
  current_revisions_count: number;
  client_approved: boolean;
  client_feedback: string;
  is_timer_running?: boolean;
  timer_started_at?: string | null;
}

export interface PaymentRecordRow {
  id: string;
  client_id: string;
  contract_id: string | null;
  bank_check_id?: string | null;
  amount: number;
  payment_date: string;
  method: number;
  reference_number: string;
  notes: string;
  is_confirmed: boolean;
}

export interface BankCheckRow {
  id: string;
  check_number: string;
  bank_name: string;
  branch_name: string;
  drawer_name: string;
  amount: number;
  issue_date: string;
  due_date: string;
  status: number;
  client_id: string;
  contract_id: string | null;
  notes: string;
}

export interface CompanyExpenseRow {
  id: string;
  title: string;
  category: number;
  amount: number;
  expense_date: string;
  team_member_id: string | null;
  notes: string;
  advance_request_id?: string | null;
  created_at?: string;
  updated_at?: string;
}

export interface SubscriptionItemRow {
  id: string;
  service_name: string;
  cost: number;
  cycle: number;
  next_renewal_date: string;
  payment_card_or_method: string;
  alert_days_before: number;
  is_active: boolean;
  notes: string;
  created_at?: string;
  updated_at?: string;
}

export interface AdvanceRequestRow {
  id: string;
  team_member_id: string;
  requested_by_user_id: string;
  amount: number;
  reason: string;
  status: 'pending' | 'approved' | 'rejected';
  admin_note: string;
  created_at: string;
}

export type ChatRoomType = 'client_admin' | 'team_dm' | 'team_group';

export interface ChatRoomRow {
  id: string;
  room_type: ChatRoomType;
  title: string;
  client_id: string | null;
  contract_id: string | null;
  created_by: string;
  created_at: string;
}

export interface ChatRoomMemberRow {
  room_id: string;
  user_id: string;
  last_read_at: string;
}

export interface ChatMessageRow {
  id: string;
  room_id: string;
  sender_id: string;
  sender_name: string;
  sender_role: string;
  reply_to_id: string | null;
  body: string;
  attachment_url: string | null;
  attachment_name: string | null;
  is_pinned?: boolean;
  pinned_by?: string;
  created_at: string;
}

export interface ClientBrandKitRow {
  id?: string;
  client_id: string;
  colors: string;
  fonts: string;
  links_notes: string;
  updated_at?: string;
}

export interface LeadProposalRow {
  id: string;
  full_name: string;
  company_name: string;
  phone: string;
  email: string;
  project_title: string;
  proposed_amount: number;
  scope: string;
  status: 'new' | 'sent' | 'approved' | 'converted' | 'archived';
  created_at: string;
}

export interface PublicContractTrackingResult {
  found: boolean;
  contract_number?: string;
  title?: string;
  status?: number;
  is_retainer?: boolean;
  client_name?: string;
  total_amount?: number;
  total_paid?: number;
  remaining_balance?: number;
  progress_percentage?: number;
  delivery_deadline?: string;
  tasks?: Array<{
    title: string;
    status: number;
    progress_percentage: number;
    deadline: string;
    client_approved: boolean;
  }>;
}

export type ZaidMemoryCategory = 'preference' | 'client_note' | 'workflow' | 'fact' | 'correction';
export type ZaidVerbosity = 'concise' | 'balanced' | 'detailed';

export interface ZaidMemoryRow {
  id: string;
  category: ZaidMemoryCategory;
  key: string;
  content: string;
  importance: number;
  usage_count: number;
  created_at: string;
  last_used_at: string;
  updated_at?: string;
}

export interface ZaidPendingAction {
  actionId: string;
  toolName: string;
  titleArabic: string;
  summaryArabic: string;
  dangerLevel: 'warning' | 'danger';
  argumentsJson: string;
  status: 'pending' | 'executed' | 'cancelled';
}

export interface ZaidChatMessageRow {
  id: string;
  thread_id: string;
  thread_title: string;
  is_pinned: boolean;
  role: 'user' | 'assistant';
  ack_phrase: string;
  content: string;
  provider_used: string;
  model_used: string;
  image_previews_json: string;
  action_logs_json: string;
  pending_confirmations_json: string;
  created_at: string;
  updated_at?: string;
}

export interface ZaidThreadSummary {
  threadId: string;
  title: string;
  isPinned: boolean;
  lastMessageAt: string;
  messageCount: number;
  preview: string;
}

export interface ZaidImageAttachment {
  fileName: string;
  contentType: string;
  dataUrl: string;
  previewDataUrl?: string;
  sizeBytes: number;
}

export interface ZaidStoredImagePreview {
  name: string;
  dataUrl: string | null;
}
