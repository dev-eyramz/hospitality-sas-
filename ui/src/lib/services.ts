/**
 * Typed API service layer — maps every backend controller endpoint
 * to a strongly-typed function. Pages call these instead of using
 * raw api.get/post strings.
 */
import { api } from './api';
import type {
  SalesSummary, SalesByItem, LaborCost, LowStockItem,
} from './types';

// ─── Auth ──────────────────────────────────────────────────────────
export const authApi = {
  me: () =>
    api.get<{ id: string; email: string; role: string; jobRoles: string[]; isActive: boolean; staffMemberId: string | null; profilePhotoUrl: string | null; lastLoginAt: string | null; createdAt: string }>('/auth/me'),

  uploadProfilePhoto: (file: File) => {
    const form = new FormData();
    form.append('file', file);
    return api.postFormData<{ profilePhotoUrl: string }>('/auth/me/photo', form);
  },

  login: (email: string, password: string) =>
    api.post<{ token: string; expiresAt: string }>('/auth/login', { email, password }),

  inviteUser: (email: string, staffMemberId?: string) =>
    api.post<{ id: string }>('/auth/users', { email, staffMemberId }),

  createManualUser: (data: { email: string; password: string; staffMemberId: string; jobRoles: string[] }) =>
    api.post<{ id: string }>('/auth/users/manual', data),

  changeRole: (userId: string, newRole: 'Owner' | 'Manager' | 'Staff') =>
    api.post<void>(`/auth/users/${userId}/role`, { newRole }),

  listUsers: () =>
    api.get<{ id: string; email: string; role: string; jobRoles: string[]; isActive: boolean; staffMemberId: string | null; profilePhotoUrl: string | null; lastLoginAt: string | null; createdAt: string }[]>('/auth/users'),

  getUser: (id: string) =>
    api.get<{ id: string; email: string; role: string; jobRoles: string[]; isActive: boolean; staffMemberId: string | null; profilePhotoUrl: string | null; lastLoginAt: string | null; createdAt: string }>(`/auth/users/${id}`),

  updateUser: (id: string, data: { email?: string; role?: string }) =>
    api.put<void>(`/auth/users/${id}`, data),

  linkStaffMember: (id: string, staffMemberId: string | null) =>
    api.put<void>(`/auth/users/${id}/staff-member`, { staffMemberId }),

  updateJobRoles: (id: string, jobRoles: string[]) =>
    api.put<{ jobRoles: string[] }>(`/auth/users/${id}/job-roles`, { jobRoles }),

  deactivateUser: (id: string) =>
    api.delete<void>(`/auth/users/${id}`),
};

export interface JobRoleOptionDto {
  roleKey: string;
  name: string;
  isCustom: boolean;
  isAssignable: boolean;
}

export const userAccessApi = {
  roles: () =>
    api.get<JobRoleOptionDto[]>('/user-access/role-permissions/roles'),
};

// ─── Tenant Audit Logs ──────────────────────────────────────────────
export interface AuditLogEntryDto {
  id: number;
  tableName: string;
  rowId: string | null;
  operation: string;
  actorUserId: string | null;
  actorIp: string | null;
  oldData: string | null;
  newData: string | null;
  correlationId: string | null;
  requestId: string | null;
  occurredAt: string;
}

export interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export const auditLogsApi = {
  list: (params?: {
    tableName?: string;
    rowId?: string;
    actorUserId?: string;
    from?: string;
    to?: string;
    page?: number;
    pageSize?: number;
  }) =>
    api.getPaged<PagedResponse<AuditLogEntryDto>>('/audit-logs', stripUndefined(params)),
};

// ─── Venues ────────────────────────────────────────────────────────
export interface VenueDto {
  id: string;
  name: string;
  venueType: string;
  createdAt: string;
  hotelCheckInTime?: string | null;
  hotelCheckOutTime?: string | null;
  hotelEarlyCheckInMinutes?: number | null;
  hotelLateCheckOutMinutes?: number | null;
  currencyCode?: string | null;
  timeZone?: string | null;
}
export interface VenueTimeZoneDto { id: string; displayName: string; }
export interface CreateVenueRequest { name: string; venueType: string; timeZone?: string; }

export const venuesApi = {
  list: (activeOnly = true) =>
    api.get<VenueDto[]>('/venues', { activeOnly: String(activeOnly) }),

  get: (id: string) =>
    api.get<VenueDto>(`/venues/${id}`),

  timeZones: () =>
    api.get<VenueTimeZoneDto[]>('/venues/time-zones'),

  create: (data: CreateVenueRequest) =>
    api.post<VenueDto>('/venues', data),

  update: (id: string, data: {
    name?: string;
    venueType?: string;
    hotelCheckInTime?: string | null;
    hotelCheckOutTime?: string | null;
    hotelEarlyCheckInMinutes?: number | null;
    hotelLateCheckOutMinutes?: number | null;
    timeZone?: string;
  }) =>
    api.put<VenueDto>(`/venues/${id}`, data),

  delete: (id: string) =>
    api.delete<void>(`/venues/${id}`),
};

// ─── Staff Members ─────────────────────────────────────────────────
export interface StaffMemberDto {
  id: string; firstName: string; lastName: string; email: string | null;
  employmentStatus: string; employmentType: string; hireDate: string | null;
  positionTitle: string | null; operationalRoles: OperationalRoleDto[];
}
export interface OperationalRoleDto {
  id: string; roleKey: string; name: string; isCustom: boolean;
}
export interface StaffRoleOptionDto {
  id: string; title: string; functionalGroup: string;
}
export interface StaffMemberDetailDto extends StaffMemberDto {
  venueId: string;
  staffRoleId: string | null;
  phone?: string | null;
  addressLine1?: string | null;
  addressLine2?: string | null;
  city?: string | null;
  region?: string | null;
  postalCode?: string | null;
  photoUrl?: string | null;
  terminationDate?: string | null;
  terminationReason?: string | null;
}
export interface CreateStaffMemberRequest {
  venueId: string; positionTitle?: string; operationalRoleIds: string[]; firstName: string; lastName: string;
  email?: string; employmentType: string; hireDate?: string;
}
export interface SetCompensationRequest {
  payType: 'Hourly' | 'Salary'; hourlyRate?: number; annualSalary?: number; effectiveFrom: string;
}
export interface TerminateRequest { terminationDate: string; reason: string; }

export const staffApi = {
  list: (params?: { venueId?: string; status?: string }) =>
    api.get<StaffMemberDto[]>('/staff-members', stripUndefined(params)),

  listAll: async () => {
    const firstPage = await api.getPaged<PagedResponse<StaffMemberDto>>(
      '/staff-members', { page: '1', pageSize: '100' },
    );
    if (firstPage.totalPages <= 1) return firstPage.items;
    const remainingPages = await Promise.all(
      Array.from({ length: firstPage.totalPages - 1 }, (_, index) =>
        api.getPaged<PagedResponse<StaffMemberDto>>(
          '/staff-members', { page: String(index + 2), pageSize: String(firstPage.pageSize) },
        )),
    );
    return [firstPage, ...remainingPages].flatMap(page => page.items);
  },

  roles: () =>
    api.get<StaffRoleOptionDto[]>('/staff-members/roles'),

  operationalRoles: () =>
    api.get<OperationalRoleDto[]>('/staff-members/operational-roles'),

  createOperationalRole: (name: string) =>
    api.post<{ id: string }>('/staff-members/operational-roles', { name }),

  renameOperationalRole: (id: string, name: string) =>
    api.put<void>(`/staff-members/operational-roles/${id}`, { name }),

  deleteOperationalRole: (id: string) =>
    api.delete<void>(`/staff-members/operational-roles/${id}`),

  get: (id: string) =>
    api.get<StaffMemberDetailDto>(`/staff-members/${id}`),

  create: (data: CreateStaffMemberRequest) =>
    api.post<{ id: string }>('/staff-members', data),

  update: (id: string, data: {
    firstName?: string; lastName?: string; email?: string; employmentType?: string; hireDate?: string;
    phone?: string; addressLine1?: string; addressLine2?: string; city?: string; region?: string;
    postalCode?: string; positionTitle?: string; operationalRoleIds?: string[];
  }) =>
    api.put<StaffMemberDto>(`/staff-members/${id}`, data),

  search: (q: string) =>
    api.get<{ id: string; firstName: string; lastName: string; email: string | null }[]>('/staff-members/search', { q }),

  setCompensation: (id: string, data: SetCompensationRequest) =>
    api.post<void>(`/staff-members/${id}/compensation`, data),

  terminate: (id: string, data: TerminateRequest) =>
    api.post<void>(`/staff-members/${id}/terminate`, data),

  rehire: (id: string, rehireDate: string) =>
    api.post<void>(`/staff-members/${id}/rehire`, { rehireDate }),

  uploadPhoto: async (id: string, file: File) => {
    const token = localStorage.getItem('auth_token');
    const tenantSubdomain = localStorage.getItem('tenant_subdomain');
    const headers: Record<string, string> = {};
    if (token) headers['Authorization'] = `Bearer ${token}`;
    if (tenantSubdomain && (window.location.hostname === 'localhost' || window.location.hostname === '127.0.0.1')) {
      headers['X-Tenant-ID'] = tenantSubdomain;
    }
    const form = new FormData();
    form.append('file', file);
    const res = await fetch(`/api/v1/staff-members/${id}/photo`, { method: 'POST', headers, body: form });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      throw new Error(err.error || err.message || `Upload failed: ${res.status}`);
    }
    return res.json() as Promise<{ photoUrl?: string }>;
  },

  getCompensationHistory: (id: string) =>
    api.get<CompensationRecord[]>(`/staff-members/${id}/compensation`),
};

export interface CompensationRecord {
  id: string; payType: string; hourlyRate: number | null; annualSalary: number | null;
  effectiveFrom: string; effectiveTo: string | null;
}

// ─── Shift Assignments ─────────────────────────────────────────────
export interface CreateAssignmentRequest {
  shiftId: string; staffMemberId: string;
}

export const shiftAssignmentsApi = {
  list: (params?: { venueId?: string; staffMemberId?: string; status?: string; from?: string; to?: string; page?: number; pageSize?: number }) =>
    api.get<{ id: string; shiftId: string; staffMemberId: string; status: string; startsAt: string; endsAt: string; label: string; createdAt: string }[]>('/shift-assignments', stripUndefined(params)),

  get: (id: string) =>
    api.get<{ id: string; shiftId: string; staffMemberId: string; status: string; startsAt: string; endsAt: string; label: string; venueId: string; createdAt: string }>(`/shift-assignments/${id}`),

  create: (data: CreateAssignmentRequest) =>
    api.post<{ id: string; overtimeWarning: boolean }>('/shift-assignments', data),

  update: (id: string, newStatus: string) =>
    api.put<void>(`/shift-assignments/${id}`, { status: newStatus }),

  cancel: (id: string) =>
    api.post<void>(`/shift-assignments/${id}/cancel`),
};

export interface OperationalShiftDto {
  id: string;
  venueId: string;
  label: string;
  startsAt: string;
  endsAt: string;
  requiredHeadcount: number;
  assignedCount: number;
  requiredOperationalRoleId: string | null;
  requiredOperationalRoleName: string | null;
}

export const operationalShiftsApi = {
  list: (params: { venueId: string; from?: string; to?: string; page?: number; pageSize?: number }) =>
    api.get<OperationalShiftDto[]>('/operational-shifts', stripUndefined(params)),

  create: (data: {
    venueId: string; label: string; startsAt: string; endsAt: string;
    requiredHeadcount: number; requiredOperationalRoleId: string | null;
  }) =>
    api.post<{ id: string }>('/operational-shifts', data),

  update: (id: string, data: {
    label?: string; startsAt?: string; endsAt?: string; requiredHeadcount?: number;
    updateRequiredOperationalRole: boolean; requiredOperationalRoleId: string | null;
  }) =>
    api.put<void>(`/operational-shifts/${id}`, data),

  delete: (id: string) =>
    api.delete<void>(`/operational-shifts/${id}`),
};

// ─── Shift Swaps ───────────────────────────────────────────────────
export const shiftSwapsApi = {
  list: (params?: { requestingStaffId?: string; status?: string }) =>
    api.get<{ id: string; shiftAssignmentId: string; requestingStaffId: string; targetStaffId: string | null; status: string; managerNotes: string | null; createdAt: string; updatedAt: string }[]>('/shift-swaps', stripUndefined(params)),

  get: (id: string) =>
    api.get<{ id: string; shiftAssignmentId: string; requestingStaffId: string; targetStaffId: string | null; status: string; managerNotes: string | null; createdAt: string; updatedAt: string }>(`/shift-swaps/${id}`),

  initiate: (shiftAssignmentId: string, requestingStaffId: string, targetStaffId?: string) =>
    api.post<{ id: string }>('/shift-swaps', { shiftAssignmentId, requestingStaffId, targetStaffId }),

  peerAccept: (swapId: string, acceptingStaffId: string) =>
    api.post<{ id: string }>(`/shift-swaps/${swapId}/peer-accept?acceptingStaffId=${encodeURIComponent(acceptingStaffId)}`, null),

  approve: (swapId: string, managerId: string, notes?: string) =>
    api.post<{ id: string }>(`/shift-swaps/${swapId}/approve`, { managerId, notes }),

  cancel: (swapId: string) =>
    api.post<{ id: string }>(`/shift-swaps/${swapId}/cancel`),

  reject: (swapId: string, managerId: string, notes?: string) =>
    api.post<{ id: string }>(`/shift-swaps/${swapId}/reject`, { managerId, notes }),

  update: (id: string, data: { targetStaffId?: string }) =>
    api.put<void>(`/shift-swaps/${id}`, data),

  delete: (id: string) =>
    api.delete<void>(`/shift-swaps/${id}`),
};

// ─── Time Clock ────────────────────────────────────────────────────
export const timeClockApi = {
  clockIn: (data: {
    staffMemberId: string; venueId: string;
    latitude: number; longitude: number; shiftAssignmentId?: string;
  }) =>
    api.post<{ id: string; geofenceVerified: boolean }>('/time-clock/clock-in', data),

  clockOut: (staffMemberId: string, latitude: number, longitude: number) =>
    api.post<{ id: string }>('/time-clock/clock-out', { staffMemberId, latitude, longitude }),

  breakStart: (staffMemberId: string) =>
    api.post<void>('/time-clock/break-start', { staffMemberId }),

  breakEnd: (staffMemberId: string) =>
    api.post<void>('/time-clock/break-end', { staffMemberId }),

  approveEntries: (venueId: string, from: string, to: string) =>
    api.post<{ approvedCount: number }>('/time-clock/approve', { venueId, from, to }),

  listEntries: (params?: { staffMemberId?: string; venueId?: string; openOnly?: boolean; from?: string; to?: string }) =>
    api.get<{ id: string; staffMemberId: string; venueId: string; shiftAssignmentId: string | null; clockInTime: string; clockOutTime: string | null; breakStartTime: string | null; breakEndTime: string | null; isGeofenceVerified: boolean; correctedByStaffId: string | null; correctionReason: string | null; approvedByStaffId: string | null; approvedAt: string | null }[]>('/time-clock', stripUndefined(params)),

  getEntry: (id: string) =>
    api.get<{ id: string; staffMemberId: string; venueId: string; shiftAssignmentId: string | null; clockInTime: string; clockOutTime: string | null; breakStartTime: string | null; breakEndTime: string | null; clockInLat: number; clockInLong: number; isGeofenceVerified: boolean; correctedByStaffId: string | null; correctionReason: string | null; correctedAt: string | null; approvedByStaffId: string | null; approvedAt: string | null; createdAt: string }>(`/time-clock/${id}`),

  updateEntry: (id: string, data: { clockInTime?: string; clockOutTime?: string; isGeofenceVerified?: boolean }) =>
    api.put<void>(`/time-clock/${id}`, data),

  deleteEntry: (id: string) =>
    api.delete<void>(`/time-clock/${id}`),
};

// ─── Time Off ──────────────────────────────────────────────────────
export const timeOffApi = {
  list: (params?: { staffMemberId?: string; status?: string }) =>
    api.get<{ id: string; staffMemberId: string; startsAt: string; endsAt: string; reason: string | null; status: string; reviewedByStaffId: string | null; reviewerNotes: string | null; createdAt: string; updatedAt: string }[]>('/time-off', stripUndefined(params)),

  get: (id: string) =>
    api.get<{ id: string; staffMemberId: string; startsAt: string; endsAt: string; reason: string | null; status: string; reviewedByStaffId: string | null; reviewerNotes: string | null; createdAt: string; updatedAt: string }>(`/time-off/${id}`),

  request: (data: { staffMemberId: string; startsAt: string; endsAt: string; reason?: string }) =>
    api.post<{ id: string }>('/time-off', data),

  getConflicts: (requestId: string) =>
    api.get<{ conflictingAssignmentIds: string[] }>(`/time-off/${requestId}/conflicts`),

  review: (requestId: string, approve: boolean, notes?: string) =>
    api.post<{ id: string }>(`/time-off/${requestId}/review`, { approve, notes }),

  update: (id: string, data: { startsAt?: string; endsAt?: string; reason?: string }) =>
    api.put<void>(`/time-off/${id}`, data),

  cancel: (id: string) =>
    api.post<void>(`/time-off/${id}/cancel`),

  delete: (id: string) =>
    api.delete<void>(`/time-off/${id}`),
};

// ─── Inventory ─────────────────────────────────────────────────────
export interface InventoryItemDto {
  id: string; name: string; unit: string; currentQuantity: number; reorderThreshold: number;
  inventoryCategoryId: string | null; sku: string | null;
}
export interface CreateInventoryItemRequest {
  venueId: string; name: string; unit: string; reorderThreshold: number; inventoryCategoryId?: string; sku?: string;
}
export interface InventoryCategoryDto { id: string; venueId: string; name: string; }
export const inventoryCategoriesApi = {
  list: (venueId: string) => api.get<InventoryCategoryDto[]>('/inventory-categories', { venueId }),
  create: (venueId: string, name: string) => api.post<{ id: string }>('/inventory-categories', { venueId, name }),
  update: (id: string, name: string) => api.put<void>(`/inventory-categories/${id}`, { name }),
  delete: (id: string) => api.delete<void>(`/inventory-categories/${id}`),
};
export interface InventoryCountDto {
  id: string; venueId: string; status: string; notes: string | null;
  createdAt: string; completedAt: string | null;
}
export interface InventoryCountLineDto {
  inventoryItemId: string; name: string; systemQuantity: number;
  countedQuantity: number; isCounted: boolean;
}
export interface InventoryCountDetailDto extends InventoryCountDto {
  lines: InventoryCountLineDto[];
}

export const inventoryApi = {
  list: (params?: { venueId?: string; lowStockOnly?: boolean; search?: string; page?: number; pageSize?: number }) =>
    api.getPaged<PagedResponse<InventoryItemDto>>('/inventory-items', stripUndefined(params)),

  get: (id: string) =>
    api.get<InventoryItemDto>(`/inventory-items/${id}`),

  create: (data: CreateInventoryItemRequest) =>
    api.post<{ id: string }>('/inventory-items', data),

  update: (id: string, data: { name?: string; reorderThreshold?: number; inventoryCategoryId?: string; clearInventoryCategory?: boolean; sku?: string; clearSku?: boolean }) =>
    api.put<InventoryItemDto>(`/inventory-items/${id}`, data),

  deactivate: (id: string) =>
    api.delete<void>(`/inventory-items/${id}`),

  listMovements: (id: string) =>
    api.get<{ id: string; movementType: string; quantityDelta: number; referenceOrderId: string | null; notes: string | null; createdAt: string }[]>(`/inventory-items/${id}/movements`),

  adjustStock: (id: string, movementType: string, quantityDelta: number, notes?: string) =>
    api.post<void>(`/inventory-items/${id}/adjust`, { movementType, quantityDelta, notes }),

  recordWaste: (id: string, quantity: number, reason: string) =>
    api.post<void>(`/inventory-items/${id}/waste`, { quantity, reason }),

  listCounts: (venueId: string) =>
    api.get<InventoryCountDto[]>('/inventory-counts', { venueId }),

  getCount: (id: string) =>
    api.get<InventoryCountDetailDto>(`/inventory-counts/${id}`),

  startCount: (data: { venueId: string; notes?: string }) =>
    api.post<{ id: string }>('/inventory-counts', data),

  recordCountLine: (countId: string, inventoryItemId: string, countedQuantity: number) =>
    api.put<void>(`/inventory-counts/${countId}/lines/${inventoryItemId}`, { countedQuantity }),

  completeCount: (id: string) =>
    api.post<{ adjustedLineCount: number }>(`/inventory-counts/${id}/complete`),
};

// ─── Menu Items ────────────────────────────────────────────────────
export interface MenuItemDto {
  id: string; name: string; category: string | null; price: number;
  isAvailable: boolean; kitchenStationId: string | null; photoUrl: string | null;
  menuCategoryId: string | null; sku: string | null; description?: string | null; currencyCode?: string | null;
}
export interface CreateMenuItemRequest {
  venueId: string; name: string; description?: string; category?: string;
  price: number; kitchenStationId?: string; menuCategoryId?: string; sku?: string;
}

export interface MenuCategoryDto { id: string; venueId: string; name: string; displayOrder: number; }
export const menuCategoriesApi = {
  list: (venueId: string) => api.get<MenuCategoryDto[]>('/menu-categories', { venueId }),
  create: (venueId: string, name: string, displayOrder: number) =>
    api.post<{ id: string }>('/menu-categories', { venueId, name, displayOrder }),
  update: (id: string, data: { name?: string; displayOrder?: number }) =>
    api.put<void>(`/menu-categories/${id}`, data),
  delete: (id: string) => api.delete<void>(`/menu-categories/${id}`),
};

export const menuItemsApi = {
  list: (params?: { venueId?: string }) =>
    api.get<MenuItemDto[]>('/menu-items', stripUndefined(params)),

  get: (id: string) =>
    api.get<MenuItemDto>(`/menu-items/${id}`),

  create: (data: CreateMenuItemRequest) =>
    api.post<{ id: string }>('/menu-items', data),

  uploadPhoto: (id: string, file: File) => {
    const form = new FormData();
    form.append('file', file);
    return api.postFormData<{ photoUrl: string }>(`/menu-items/${id}/photos`, form);
  },

  deletePhoto: (id: string) =>
    api.delete<void>(`/menu-items/${id}/photos`),

  update: (id: string, data: { name?: string; description?: string; category?: string; price?: number; kitchenStationId?: string; menuCategoryId?: string; clearMenuCategory?: boolean; sku?: string; clearSku?: boolean }) =>
    api.put<MenuItemDto>(`/menu-items/${id}`, data),

  deactivate: (id: string) =>
    api.delete<void>(`/menu-items/${id}`),

  setAvailability: (menuItemId: string, isAvailable: boolean, reason?: string) =>
    api.post<void>(`/menu-items/${menuItemId}/availability`, { isAvailable, reason }),

  addIngredient: (menuItemId: string, inventoryItemId: string, quantityRequired: number) =>
    api.post<{ id: string }>(`/menu-items/${menuItemId}/ingredients`, { inventoryItemId, quantityRequired }),

  checkAvailability: (menuItemId: string) =>
    api.get<{ available: boolean; reason: string | null }>(`/menu-items/${menuItemId}/availability`),
};

export interface CatalogImportRowPreviewDto {
  rowNumber: number;
  action: string;
  errors: string[];
  values: Record<string, string | null>;
}
export interface CatalogImportPreviewDto {
  batchId: string;
  importType: string;
  fileName: string;
  totalRows: number;
  validRows: number;
  errorRows: number;
  rows: CatalogImportRowPreviewDto[];
}
export const catalogImportsApi = {
  preview: (data: {
    importType: string;
    fileName: string;
    venueId: string | null;
    rows: Record<string, string | null>[];
  }) => api.post<CatalogImportPreviewDto>('/catalog-imports/preview', data),

  apply: (batchId: string) => api.post<void>(`/catalog-imports/${batchId}/apply`, {}),
};

// ─── Kitchen ───────────────────────────────────────────────────────
export interface KitchenStationDto {
  id: string; name: string; displayOrder: number;
  warningThresholdMinutes: number; lateThresholdMinutes: number;
}
export interface KitchenVenueTimingSettingsDto {
  warningThresholdMinutes: number; lateThresholdMinutes: number;
}
export interface KitchenRecipeIngredientDto {
  inventoryItemId: string; name: string; unit: string | null;
  requiredQuantity: number; currentStock: number | null; unitCost: number | null;
}
export interface KitchenTicketDto {
  id: string; orderId: string; orderNumber: number; status: string;
  fulfillmentType: string; orderStatus: string; stationName: string | null; deliveryStatus: string | null;
  firedAt: string; elapsedSeconds: number; ageSeverity: 'OnTime' | 'Warning' | 'Late';
  lines: {
    menuItemId: string; menuItemName: string; quantity: number; notes: string | null;
    recipeIngredients: KitchenRecipeIngredientDto[];
  }[];
}
export interface KitchenProductionEntryDto {
  id: string; venueId: string; productionDate: string; menuItemId: string; menuItemName: string;
  plannedQuantity: number; cookedQuantity: number; readyQuantity: number; servedQuantity: number;
  leftoverQuantity: number; dueAt: string | null; notes: string | null; updatedAt: string;
}
export interface KitchenManualTicketDto {
  id: string; venueId: string; stationId: string | null; stationName: string | null;
  menuItemId: string | null; title: string; quantity: number; instructions: string | null;
  status: string; dueAt: string | null; createdAt: string; orderId: string | null; orderNumber: number | null;
}
export interface KitchenTeamMessageDto {
  id: string; venueId: string; ticketId: string | null; orderId: string | null;
  orderNumber: number | null; manualTicketId: string | null;
  authorName: string; message: string; createdAt: string;
}

export const kitchenApi = {
  getTimingSettings: (venueId: string) =>
    api.get<KitchenVenueTimingSettingsDto>(`/kitchen/venues/${venueId}/timing-settings`),

  updateTimingSettings: (venueId: string, settings: KitchenVenueTimingSettingsDto) =>
    api.put<void>(`/kitchen/venues/${venueId}/timing-settings`, settings),

  listStations: (venueId: string) =>
    api.get<KitchenStationDto[]>('/kitchen/stations', { venueId }),

  getStation: (id: string) =>
    api.get<KitchenStationDto>(`/kitchen/stations/${id}`),

  createStation: (data: {
    venueId: string; name: string; displayOrder: number;
    warningThresholdMinutes: number; lateThresholdMinutes: number;
  }) => api.post<{ id: string }>('/kitchen/stations', data),

  updateStation: (id: string, data: {
    name?: string; displayOrder?: number; warningThresholdMinutes?: number; lateThresholdMinutes?: number;
  }) =>
    api.put<KitchenStationDto>(`/kitchen/stations/${id}`, data),

  deactivateStation: (id: string) =>
    api.delete<void>(`/kitchen/stations/${id}`),

  reorderStations: (orderedStationIds: string[]) =>
    api.put<void>('/kitchen/stations/reorder', { orderedStationIds }),

  listTickets: (params?: {
    stationId?: string; venueId?: string; activeOnly?: boolean; unroutedOnly?: boolean; date?: string;
  }) =>
    api.get<KitchenTicketDto[]>('/kitchen/tickets', stripUndefined(params)),

  listProduction: (venueId: string, date: string) =>
    api.get<KitchenProductionEntryDto[]>('/kitchen/production', { venueId, date }),

  saveProduction: (data: {
    venueId: string; productionDate: string; menuItemId: string;
    plannedQuantity: number; cookedQuantity: number; readyQuantity: number;
    servedQuantity: number; leftoverQuantity: number; dueAt?: string; notes?: string;
  }) =>
    api.put<KitchenProductionEntryDto>('/kitchen/production', data),

  listManualTickets: (venueId: string, activeOnly = true) =>
    api.get<KitchenManualTicketDto[]>('/kitchen/manual-tickets', { venueId, activeOnly: String(activeOnly) }),

  createManualTicket: (data: {
    venueId: string; stationId?: string; menuItemId?: string; title: string; quantity: number;
    instructions?: string; dueAt?: string;
  }) =>
    api.post<{ id: string }>('/kitchen/manual-tickets', data),

  updateManualTicketStatus: (id: string, newStatus: string, reason?: string) =>
    api.post<void>(`/kitchen/manual-tickets/${id}/status`, { newStatus, reason }),

  listTeamMessages: (venueId: string) =>
    api.get<KitchenTeamMessageDto[]>('/kitchen/team-messages', { venueId }),

  createTeamMessage: (data: {
    venueId: string; ticketId?: string; orderId?: string; manualTicketId?: string; message: string;
  }) =>
    api.post<KitchenTeamMessageDto>('/kitchen/team-messages', data),

  adjustInventory: (id: string, movementType: 'Wasted' | 'Adjusted', quantityDelta: number, notes: string) =>
    api.post<void>(`/kitchen/inventory/${id}/adjust`, { movementType, quantityDelta, notes }),

  getTicket: (id: string) =>
    api.get<KitchenTicketDto>(`/kitchen/tickets/${id}`),

  updateTicketStatus: (ticketId: string, newStatus: string) =>
    api.post<void>(`/kitchen/tickets/${ticketId}/status`, { newStatus }),

  voidTicket: (ticketId: string, reason: string) =>
    api.post<void>(`/kitchen/tickets/${ticketId}/void`, { reason }),
};

// ─── Orders ────────────────────────────────────────────────────────
export interface OrderSummary {
  id: string; orderNumber: string; fulfillmentType: string;
  status: string; total: number; placedAt: string;
  customerName: string | null; customerPhone: string | null;
  paymentMethod: string | null; paymentStatus: string;
}
export interface OrderWorkflowOptionsDto {
  statuses: string[];
  fulfillmentTypes: string[];
  channels: string[];
  allowedTransitions: Record<string, string[]>;
  lineMutableStatuses: string[];
  currencyCode: string;
}
export interface OrderDetail {
  id: string; orderNumber: string; fulfillmentType: string; channel: string;
  status: string; subtotal: number; tax: number; tipAmount: number;
  discountAmount: number; discountReason: string | null;
  total: number; paymentStatus: string; latestPaymentStatus: string | null; paymentMethod: string | null;
  customerName: string | null; customerPhone: string | null; placedAt: string;
  lines: {
    id: string; menuItemNameSnapshot: string; quantity: number; unitPrice: number;
    lineTotal: number; taxAmount: number; isVoided: boolean; voidReason: string | null; notes: string | null;
  }[];
}
export interface OrderSplitDto {
  id: string;
  label: string;
  subtotal: number;
  tax: number;
  tipAmount: number;
  total: number;
  paymentStatus: string;
  createdAt: string;
}
export interface PlaceOrderRequest {
  venueId: string; fulfillmentType: string; channel: string;
  lines: { menuItemId: string; quantity: number; notes?: string }[];
  diningTableId?: string; customerName: string; customerPhone: string; paymentMethod: string;
  deliveryAddress?: { street: string; city?: string; region?: string; postalCode?: string; country?: string; notes?: string };
  servedByStaffMemberId?: string;
}

export interface PaymentCollectionOptionsDto {
  provider: string;
  partners: { code: string; accountType: string; name: string | null }[];
  supportsHostedCardCheckout: boolean;
}

export interface PaymentCollectionRequest {
  channel: 'mobile_money' | 'card';
  partnerCode?: string;
  accountNumber?: string;
  accountName?: string;
  email?: string;
  narration?: string;
  expiryDateMonth?: number;
  expiryDateYear?: number;
  cvv?: string;
}

export const ordersApi = {
  workflowOptions: (venueId?: string) =>
    api.get<OrderWorkflowOptionsDto>('/orders/workflow-options', stripUndefined({ venueId })),

  list: (venueId: string, status?: string) =>
    api.get<OrderSummary[]>('/orders', stripUndefined({ venueId, status })),

  listForDate: (venueId: string, date: string) =>
    api.get<OrderSummary[]>('/orders', { venueId, date, page: '1', pageSize: '100' }),

  get: (id: string) =>
    api.get<OrderDetail>(`/orders/${id}`),

  place: (data: PlaceOrderRequest) =>
    api.post<{ id: string; orderNumber: number; total: number }>('/orders', data),

  updateStatus: (id: string, newStatus: string) =>
    api.post<void>(`/orders/${id}/status`, { newStatus }),

  setTip: (id: string, tipAmount: number) =>
    api.post<void>(`/orders/${id}/tip`, { tipAmount }),

  cancel: (id: string, reason: string) =>
    api.post<void>(`/orders/${id}/cancel`, { reason }),

  update: (id: string, data: { customerName?: string; customerPhone?: string; diningTableId?: string; servedByStaffMemberId?: string; notes?: string; deliveryAddress?: { street: string; city?: string; region?: string; postalCode?: string; country?: string; notes?: string } }) =>
    api.put<void>(`/orders/${id}`, data),

  addLine: (id: string, menuItemId: string, quantity: number, notes?: string) =>
    api.post<void>(`/orders/${id}/lines`, { menuItemId, quantity, notes: notes || undefined }),

  voidLine: (id: string, lineId: string, reason: string) =>
    api.post<void>(`/orders/${id}/lines/${lineId}/void`, { reason }),

  applyDiscount: (id: string, amount: number, reason: string) =>
    api.post<void>(`/orders/${id}/discount`, { amount, reason }),

  comp: (id: string, compedByStaffId: string, reason: string) =>
    api.post<void>(`/orders/${id}/comp`, { compedByStaffId, reason }),

  getReceipt: (id: string) =>
    api.get<{
      id: string; orderNumber: string; orderDate?: string; placedAt: string;
      customerName: string | null; customerPhone: string | null; paymentMethod: string | null;
      lines: { menuItemNameSnapshot: string; quantity: number; unitPrice: number; lineTotal: number }[];
      subtotal: number; tax: number; discountAmount: number; tipAmount: number;
      total: number; paymentStatus: string;
    }>(`/orders/${id}/receipt`),

  listSplits: (orderId: string) =>
    api.get<OrderSplitDto[]>(`/orders/${orderId}/splits`),

  createEvenSplits: (orderId: string, count: number) =>
    api.post<{ splitIds: string[] }>(`/orders/${orderId}/splits/even`, { count }),

  createItemizedSplits: (orderId: string, splits: {
    label: string;
    lineAllocations: { orderLineItemId: string; quantity: number }[];
  }[]) =>
    api.post<{ splitIds: string[] }>(`/orders/${orderId}/splits/itemized`, { splits }),

  delete: (id: string) =>
    api.delete<void>(`/orders/${id}`),
};

// ─── Promotions ────────────────────────────────────────────────────
export interface PromotionDto {
  id: string;
  venueId: string;
  code: string;
  description: string | null;
  discountType: 'Percent' | 'Fixed';
  discountValue: number;
  isActive: boolean;
  startsAt: string | null;
  endsAt: string | null;
  maxRedemptions: number | null;
  redemptionCount: number;
}

export const promotionsApi = {
  list: (venueId: string) => api.get<PromotionDto[]>('/promotions', { venueId }),
  create: (data: {
    venueId: string; code: string; description?: string; discountType: 0 | 1;
    discountValue: number; startsAt?: string; endsAt?: string; maxRedemptions?: number;
  }) => api.post<{ id: string }>('/promotions', data),
  update: (id: string, data: {
    description?: string; isActive?: boolean; startsAt?: string; endsAt?: string; maxRedemptions?: number;
  }) => api.put<void>(`/promotions/${id}`, data),
  delete: (id: string) => api.delete<void>(`/promotions/${id}`),
  redeem: (orderId: string, code: string) =>
    api.post<{ discountAmount: number }>(`/promotions/redeem?orderId=${encodeURIComponent(orderId)}`, { code }),
};

// ─── Payments ──────────────────────────────────────────────────────
export const paymentsApi = {
  collectionOptions: () =>
    api.get<PaymentCollectionOptionsDto>('/payments/collection-options'),

  list: (params?: { orderId?: string; status?: string }) =>
    api.get<{ id: string; orderId: string; orderSplitId: string | null; provider: string; providerPaymentIntentId: string | null; paymentMethod: string | null; amount: number; currency: string; status: string; failureReason: string | null; createdAt: string; succeededAt: string | null; refundedAt: string | null; journalEntryId: string | null; refundJournalEntryId: string | null; refundPaymentMethod: string | null; refundReference: string | null }[]>('/payments', stripUndefined(params)),

  get: (id: string) =>
    api.get<{ id: string; orderId: string; orderSplitId: string | null; provider: string; providerPaymentIntentId: string | null; paymentMethod: string | null; amount: number; currency: string; status: string; failureReason: string | null; createdAt: string; succeededAt: string | null; refundedAt: string | null; journalEntryId: string | null; refundJournalEntryId: string | null; refundPaymentMethod: string | null; refundReference: string | null }>(`/payments/${id}`),
  refresh: (id: string) =>
    api.post<{ status: string; createdAt: string; succeededAt: string | null }>(`/payments/${id}/refresh`),

  initiate: (orderId: string, collection?: PaymentCollectionRequest) =>
    api.post<{ paymentId: string; status: string; clientSecret: string | null; redirectHtml: string | null }>(
      `/payments/orders/${orderId}/initiate`, collection),

  recordManualOrderPayment: (orderId: string, data: {
    idempotencyKey: string; amount: number; paymentMethod: 'cash' | 'bank_transfer'; reference?: string;
  }) => api.post<{ paymentId: string; accountingPending: boolean; error?: string | null }>(
    `/payments/orders/${orderId}/manual`, data),

  refund: (orderId: string) =>
    api.post<{ accountingPending: boolean; warning?: string | null }>(`/payments/orders/${orderId}/refund`),
  refundSplit: (splitId: string) =>
    api.post<{ accountingPending: boolean; warning?: string | null }>(`/payments/splits/${splitId}/refund`),
  recordManualRefund: (paymentId: string, data: { paymentMethod: 'cash' | 'bank_transfer'; reference: string }) =>
    api.post<{ accountingPending: boolean; warning?: string | null }>(`/payments/${paymentId}/refund-manual`, data),

  update: (id: string, data: { amount?: number; currency?: string }) =>
    api.put<void>(`/payments/${id}`, data),

  delete: (id: string) =>
    api.delete<void>(`/payments/${id}`),
};

// ─── Payroll ───────────────────────────────────────────────────────
export interface PayrollRunSummary {
  id: string; periodStart: string; periodEnd: string; status: string;
  totalGross: number; totalTax: number; totalNet: number; currencyCode: string;
  baseCurrencyCode: string; accrualFxRate: number | null;
  paymentDate: string | null; paymentFxRate: number | null; paymentFxDifferenceBaseAmount: number | null;
  journalEntryId: string | null; paymentJournalEntryId: string | null;
}
export interface PayrollRunDetail {
  id: string; periodStart: string; periodEnd: string; status: string;
  createdAt: string; finalizedAt: string | null; paidAt: string | null;
  currencyCode: string; baseCurrencyCode: string; accrualFxRate: number | null;
  accruedNetPayableBaseAmount: number | null; paymentDate: string | null;
  paymentFxRate: number | null; paymentFxDifferenceBaseAmount: number | null;
  journalEntryId: string | null; paymentJournalEntryId: string | null;
  totalGross: number; totalTax: number; totalNet: number;
  lines: {
    staffMemberId: string; staffMemberName: string; payType: string;
    regularHours: number; overtimeHours: number; hourlyRateSnapshot: number;
    salarySnapshot: number; basicPay: number; overtimePay: number; grossPay: number;
    taxableGross: number | null; employeeTaxes: number; employeeDeductions: number;
    employerContributions: number; netPay: number | null; currencyCode: string | null;
    taxResidency: string | null; taxCategory: string | null; deductionsSnapshotJson: string | null;
  }[];
}
export interface PayrollRules {
  overtimeThresholdHours: number;
  overtimeMultiplier: number;
  includeTipsInPayroll: boolean;
  weekStartDay: number;
  minimumRestHours: number;
}
export interface PayrollJurisdiction {
  id: string; countryCode: string; regionCode: string | null; currencyCode: string; taxYear: number;
  effectiveFrom: string; effectiveTo: string | null; rulesVersion: string; sourceUrl: string | null;
  status: string; isActive: boolean; taxRulesJson: string;
}
export interface PayrollStaffProfile {
  id: string; staffMemberId: string; staffName: string; payrollJurisdictionId: string;
  taxResidency: string; taxCategory: string; isJuniorStaff: boolean;
  effectiveFrom: string; effectiveTo: string | null;
}
export interface PayrollDeductionType {
  id: string; code: string; name: string; calculationType: string; calculationBasis: string;
  jurisdictionId: string | null; isEmployeeDeduction: boolean; isEmployerContribution: boolean;
  isPreTax: boolean; isActive: boolean;
}
export interface PayrollStaffDeduction {
  id: string; staffMemberId: string; deductionTypeId: string; code: string; name: string;
  fixedAmount: number | null; percentage: number | null; effectiveFrom: string;
  effectiveTo: string | null; isActive: boolean;
}
export interface PayrollFilingBatch {
  id: string; jurisdictionId: string; filingType: string; periodStart: string; periodEnd: string;
  status: string; submissionReference: string | null; submittedAt: string | null; createdAt: string;
}
export interface PayrollAccountMapping {
  wageExpenseAccountId: string;
  employerContributionExpenseAccountId: string;
  employeeTaxPayableAccountId: string;
  employeeDeductionPayableAccountId: string;
  netPayableAccountId: string;
  paymentAssetAccountId: string;
}
export interface PayrollPayslipSummary {
  id: string; staffMemberId: string; staffName: string; grossPay: number;
  netPay: number; currencyCode: string; issuedAt: string | null;
}
export interface SalaryBeneficiarySummary {
  staffMemberId: string; staffName: string; beneficiaryId: string | null;
  provider: string | null; paypartnerCode: string | null; accountType: string | null;
  accountName: string | null; accountNumberMasked: string | null; currency: string | null;
  isActive: boolean;
}
export interface SalaryPayoutPartner {
  paypartnerCode: string; accountType: string; name: string | null;
}
export interface SalaryPayoutAccount {
  configured: boolean; provider: string | null; currency: string | null;
  availableBalance: number | null; accountNumberMasked: string | null;
}
export interface SalaryPayoutItem {
  payslipId: string; staffMemberId: string; staffName: string; netPay: number;
  currencyCode: string; beneficiaryId: string | null; accountNumberMasked: string | null;
  payoutId: string | null; status: string; failureReason: string | null;
}
export interface SalaryPayoutBatch {
  payrollRunId: string; runStatus: string; isPaid: boolean; currencyCode: string;
  payments: SalaryPayoutItem[];
}

export const payrollApi = {
  getRules: () =>
    api.get<PayrollRules>('/payroll/overtime-rules'),

  updateRules: (rules: PayrollRules) =>
    api.put<void>('/payroll/overtime-rules', rules),

  listRuns: () =>
    api.get<PayrollRunSummary[]>('/payroll/runs'),

  getAccountMapping: () =>
    api.get<PayrollAccountMapping | null>('/payroll/account-mapping'),

  updateAccountMapping: (mapping: PayrollAccountMapping) =>
    api.put<void>('/payroll/account-mapping', mapping),

  listJurisdictions: () =>
    api.get<PayrollJurisdiction[]>('/payroll/jurisdictions'),

  createJurisdiction: (jurisdiction: {
    countryCode: string; regionCode: string | null; currencyCode: string; taxYear: number;
    effectiveFrom: string; effectiveTo: string | null; rulesVersion: string;
    sourceUrl: string | null; taxRulesJson: string | null;
  }) =>
    api.post<{ id: string }>('/payroll/jurisdictions', jurisdiction),

  approveJurisdiction: (id: string) =>
    api.post<void>(`/payroll/jurisdictions/${id}/approve`),

  listStaffProfiles: () =>
    api.get<PayrollStaffProfile[]>('/payroll/staff-profiles'),

  createStaffProfile: (staffMemberId: string, profile: {
    payrollJurisdictionId: string; taxResidency: 'Resident' | 'NonResident';
    taxCategory: 'Employee' | 'Casual'; isJuniorStaff: boolean;
    effectiveFrom: string; effectiveTo: string | null;
  }) =>
    api.post<{ id: string }>(`/payroll/staff/${staffMemberId}/profile`, profile),

  closeStaffProfile: (id: string, effectiveTo: string) =>
    api.post<void>(`/payroll/staff-profiles/${id}/close`, { effectiveTo }),

  listDeductionTypes: () =>
    api.get<PayrollDeductionType[]>('/payroll/deduction-types'),

  createDeductionType: (type: {
    code: string; name: string; calculationType: 'Fixed' | 'Percentage';
    calculationBasis: 'BasicPay' | 'GrossPay'; jurisdictionId: string | null;
    isEmployeeDeduction: boolean; isEmployerContribution: boolean; isPreTax: boolean;
  }) =>
    api.post<{ id: string }>('/payroll/deduction-types', type),

  createStaffDeduction: (staffMemberId: string, assignment: {
    deductionTypeId: string; fixedAmount: number | null; percentage: number | null;
    effectiveFrom: string; effectiveTo: string | null;
  }) =>
    api.post<{ id: string }>(`/payroll/staff/${staffMemberId}/deductions`, assignment),

  listStaffDeductions: (staffMemberId: string) =>
    api.get<PayrollStaffDeduction[]>(`/payroll/staff/${staffMemberId}/deductions`),

  deactivateStaffDeduction: (id: string) =>
    api.post<void>(`/payroll/deduction-assignments/${id}/deactivate`),

  listFilingBatches: () =>
    api.get<PayrollFilingBatch[]>('/payroll/filings'),

  getFiling: (id: string) =>
    api.get<PayrollFilingBatch & { details?: unknown[]; submissionReference?: string | null }>(`/payroll/filings/${id}`),

  createFilingBatch: (filing: {
    jurisdictionId: string; filingType: string; periodStart: string; periodEnd: string;
  }) =>
    api.post<{ id: string; status: string }>('/payroll/filings', filing),

  submitFilingBatch: (id: string, submissionReference: string) =>
    api.post<void>(`/payroll/filings/${id}/submit`, { submissionReference }),

  getRun: (id: string) =>
    api.get<PayrollRunDetail>(`/payroll/runs/${id}`),

  listRunPayslips: (id: string) =>
    api.get<PayrollPayslipSummary[]>(`/payroll/runs/${id}/payslips`),

  downloadPayslipPdf: (id: string) =>
    api.getBlob(`/payroll/payslips/${id}/pdf`),

  listRunCurrencies: () =>
    api.get<string[]>('/payroll/run-currencies'),

  runPayroll: (periodStart: string, periodEnd: string, currencyCode: string) =>
    api.post<{ id: string }>('/payroll/runs', { periodStart, periodEnd, currencyCode }),

  finalize: (id: string) =>
    api.post<void>(`/payroll/runs/${id}/finalize`),

  listSalaryBeneficiaries: () =>
    api.get<SalaryBeneficiarySummary[]>('/payroll/salary-beneficiaries'),

  saveSalaryBeneficiary: (staffMemberId: string, data: {
    partnerCode: string; accountType: string; accountName: string;
    accountNumber: string; currency: string;
  }) =>
    api.put<SalaryBeneficiarySummary>(`/payroll/staff/${staffMemberId}/salary-beneficiary`, data),

  setSalaryBeneficiaryActive: (staffMemberId: string, isActive: boolean) =>
    api.put<void>(`/payroll/staff/${staffMemberId}/salary-beneficiary/active`, { isActive }),

  listSalaryPayoutPartners: () =>
    api.get<SalaryPayoutPartner[]>('/payroll/salary-payout-partners'),

  getSalaryPayoutAccount: () =>
    api.get<SalaryPayoutAccount | null>('/payroll/salary-payout-account'),

  listRunSalaryPayouts: (id: string) =>
    api.get<SalaryPayoutBatch>(`/payroll/runs/${id}/salary-payouts`),

  payRunSalaries: (id: string, paymentDate: string, retryFailed = false) =>
    api.post<{ error: string | null; batch: SalaryPayoutBatch }>(
      `/payroll/runs/${id}/salary-payouts`, { paymentDate, retryFailed }),

  markPaid: (id: string, paymentDate: string) =>
    api.post<void>(`/payroll/runs/${id}/mark-paid`, { paymentDate }),

  void: (id: string) =>
    api.post<void>(`/payroll/runs/${id}/void`),

  updateRun: (id: string, data: { periodStart?: string; periodEnd?: string }) =>
    api.put<void>(`/payroll/runs/${id}`, data),

  deleteRun: (id: string) =>
    api.delete<void>(`/payroll/runs/${id}`),
};

// ─── Reports ───────────────────────────────────────────────────────
export interface PnlReport {
  revenue: number; laborCost: number; netBeforeCogsAndOverhead: number;
  periodStart: string; periodEnd: string;
}
export interface HourlySalesPoint { hour: number; revenue: number; orderCount: number; }
export interface StaffPerformanceLine { staffMemberId: string; staffName: string; ordersServed: number; tipsEarned: number; revenueServed: number; }
export interface KitchenPerformanceReport { ticketCount: number; averageTicketMinutes: number; latePercent: number; slaMinutes: number; }
export interface CustomerReport { totalCustomers: number; repeatCustomers: number; averageLifetimeValue: number; }
export interface ComparisonReport { current: SalesSummary; previous: SalesSummary; revenueChangePercent: number; }
export interface CustomerLtvLine { customerId: string; customerName: string; lifetimeValue: number; visitCount: number; }
export interface InventoryValuationLine { inventoryItemId: string; name: string; currentQuantity: number; unitCost: number | null; value: number | null; }
export interface InventoryValuationReport { totalValue: number; itemsMissingCost: number; lines: InventoryValuationLine[]; }

export const reportsApi = {
  salesSummary: (venueId: string, from: string, to: string) =>
    api.get<SalesSummary>('/reports/sales-summary', { venueId, from, to }),

  salesByItem: (venueId: string, from: string, to: string) =>
    api.get<SalesByItem[]>('/reports/sales-by-item', { venueId, from, to }),

  laborCost: (venueId: string, from: string, to: string) =>
    api.get<LaborCost>('/reports/labor-cost', { venueId, from, to }),

  lowStock: (venueId: string) =>
    api.get<{ count: number; items: LowStockItem[] }>('/reports/low-stock', { venueId }),

  pnl: (venueId: string, from: string, to: string) =>
    api.get<PnlReport>('/reports/pnl', { venueId, from, to }),

  salesHourly: (venueId: string, from: string, to: string) =>
    api.get<HourlySalesPoint[]>('/reports/sales-hourly', { venueId, from, to }),

  staffPerformance: (venueId: string, from: string, to: string) =>
    api.get<StaffPerformanceLine[]>('/reports/staff-performance', { venueId, from, to }),

  kitchen: (venueId: string, from: string, to: string, slaMinutes = 15) =>
    api.get<KitchenPerformanceReport>('/reports/kitchen', { venueId, from, to, slaMinutes: String(slaMinutes) }),

  customers: () =>
    api.get<CustomerReport>('/reports/customers'),

  comparison: (venueId: string, from: string, to: string) =>
    api.get<ComparisonReport>('/reports/comparison', { venueId, from, to }),

  customerLtv: (top = 20) =>
    api.get<CustomerLtvLine[]>('/reports/customer-ltv', { top: String(top) }),

  inventoryValuation: (venueId: string) =>
    api.get<InventoryValuationReport>('/reports/inventory-valuation', { venueId }),

  export: (reportType: string, format: 'csv' | 'xlsx' | 'pdf' = 'csv', params: Record<string, string | number | undefined> = {}) =>
    api.getBlob(`/reports/${reportType}/export?${new URLSearchParams(stripUndefined({ format, ...params }) as Record<string, string>).toString()}`),

  createSavedReport: (data: { name: string; reportType: string; venueId?: string; configuration?: string }) =>
    api.post<{ id: string }>('/reports/saved-reports', data),

  listSavedReports: () =>
    api.get<{ id: string; name: string; reportType: string; venueId: string | null; configuration: string | null; createdAt: string }[]>('/reports/saved-reports'),

  getSavedReport: (id: string) =>
    api.get<{ id: string; name: string; reportType: string; venueId: string | null; configuration: string | null; createdAt: string }>(`/reports/saved-reports/${id}`),

  updateSavedReport: (id: string, data: { name?: string; reportType?: string; venueId?: string; configuration?: string }) =>
    api.put<void>(`/reports/saved-reports/${id}`, data),

  deleteSavedReport: (id: string) =>
    api.delete<void>(`/reports/saved-reports/${id}`),
};

// ─── Reservations ──────────────────────────────────────────────────
export interface ReservationDto {
  id: string; customerName: string; customerPhone: string | null;
  partySize: number; reservationTime: string; status: string;
  diningTableId: string | null; notes: string | null;
  serviceTotal?: number; depositRequiredAmount?: number; depositCollectedAmount?: number;
  noShowFeeAmount?: number; paymentHoldExpiresAt?: string | null;
}
export interface CreateReservationRequest {
  venueId: string; customerName: string; customerPhone?: string;
  partySize: number; reservationTime: string; notes?: string;
  servicePackageId?: string;
  collection?: PaymentCollectionRequest;
}
export interface BookingPaymentSettingsDto {
  tableDepositEnabled: boolean;
  tableDepositCalculationType: 'Fixed' | 'Percentage';
  tableDepositValue: number;
  tableNoShowFeeCalculationType: 'Fixed' | 'Percentage';
  tableNoShowFeeValue: number;
  paymentHoldMinutes: number;
}
export interface ReservationServicePackageDto {
  id: string; venueId: string; name: string; description: string | null;
  price: number; pricingBasis: 'PerGuest' | 'PerBooking'; currencyCode: string; isActive: boolean;
  items: { menuItemId: string; name: string; quantity: number; quantityBasis: 'PerGuest' | 'PerBooking' }[];
}
export interface BookingPaymentStartDto {
  id?: string;
  status: string;
  depositAmount: number;
  currency: string | null;
  paymentAttemptId: string | null;
  clientSecret: string | null;
  redirectHtml: string | null;
}
export interface BookingPaymentAttemptDto {
  id: string; provider: string; channel: string; amount: number; currencyCode: string; status: string;
  failureReason: string | null; holdExpiresAt: string; succeededAt: string | null;
  noShowFeeAmount: number; refundAmount: number; refundFailureReason: string | null; refundedAt: string | null;
}

export interface ReservationAvailabilitySlot {
  slotTime: string;
  remainingCapacity: number;
  fitsRequestedParty: boolean;
}

export const reservationsApi = {
  list: (venueId: string, params?: { date?: string; status?: string }) =>
    api.get<ReservationDto[]>('/reservations', stripUndefined({ venueId, ...params })),

  listForDate: (venueId: string, date: string) =>
    api.get<ReservationDto[]>('/reservations', { venueId, date, page: '1', pageSize: '100' }),

  get: (id: string) =>
    api.get<ReservationDto & { createdAt: string; seatedAt: string | null; completedAt: string | null; cancelledAt: string | null }>(`/reservations/${id}`),

  availability: (params: { venueId: string; date: string; partySize: number; windowStart?: string; windowEnd?: string; durationMinutes?: number }) =>
    api.get<ReservationAvailabilitySlot[]>('/reservations/availability', stripUndefined(params)),

  getAvailabilitySettings: (venueId: string) =>
    api.get<{ reservationDurationMinutes: number; availabilityIntervalMinutes: number }>(
      `/reservations/venues/${venueId}/availability-settings`
    ),

  updateAvailabilitySettings: (venueId: string, settings: {
    reservationDurationMinutes: number; availabilityIntervalMinutes: number;
  }) => api.put<void>(`/reservations/venues/${venueId}/availability-settings`, settings),

  getPaymentSettings: () => api.get<BookingPaymentSettingsDto>('/reservations/payment-settings'),
  updatePaymentSettings: (settings: BookingPaymentSettingsDto) =>
    api.put<void>('/reservations/payment-settings', settings),
  listPackages: (venueId: string) =>
    api.get<ReservationServicePackageDto[]>(`/reservations/venues/${venueId}/service-packages`),
  savePackage: (venueId: string, data: Omit<ReservationServicePackageDto, 'id' | 'items'> & {
    id?: string; items: { menuItemId: string; quantity: number; quantityBasis: 'PerGuest' | 'PerBooking' }[];
  }) => api.post<{ id: string }>(`/reservations/venues/${venueId}/service-packages`, data),
  paymentOptions: () => api.get<PaymentCollectionOptionsDto>('/reservations/payment-options'),
  paymentAttempts: (id: string) => api.get<BookingPaymentAttemptDto[]>(`/reservations/${id}/payment-attempts`),
  refreshPaymentAttempt: (id: string) =>
    api.post<{ status: string; bookingId: string }>(`/reservations/payment-attempts/${id}/refresh`),

  create: (data: CreateReservationRequest) =>
    api.post<BookingPaymentStartDto>('/reservations', data),

  update: (id: string, data: { customerName?: string; customerPhone?: string; partySize?: number; reservationTime?: string; notes?: string }) =>
    api.put<void>(`/reservations/${id}`, data),

  confirm: (id: string) => api.post<void>(`/reservations/${id}/confirm`),
  seat: (id: string, diningTableId: string) => api.post<void>(`/reservations/${id}/seat`, { diningTableId }),
  complete: (id: string) => api.post<void>(`/reservations/${id}/complete`),
  noShow: (id: string) => api.post<{ refundWarning: string | null }>(`/reservations/${id}/no-show`),
  cancel: (id: string) => api.post<void>(`/reservations/${id}/cancel`),
};

// ─── Waitlist ──────────────────────────────────────────────────────
export interface WaitlistEntryDto {
  id: string; customerName: string; customerPhone: string | null;
  partySize: number; quotedWaitMinutes: number | null;
  status: string; joinedAt: string;
}

export const waitlistApi = {
  list: (venueId: string, activeOnly = true) =>
    api.get<WaitlistEntryDto[]>('/waitlist', { venueId, activeOnly: String(activeOnly) }),

  join: (data: {
    venueId: string; customerName: string; customerPhone?: string;
    partySize: number; quotedWaitMinutes?: number;
  }) =>
    api.post<{ id: string }>('/waitlist', data),

  notify: (id: string) => api.post<void>(`/waitlist/${id}/notify`),
  seat: (id: string, diningTableId: string) => api.post<void>(`/waitlist/${id}/seat`, { diningTableId }),
  cancel: (id: string) => api.post<void>(`/waitlist/${id}/cancel`),

  get: (id: string) =>
    api.get<{ id: string; venueId: string; customerName: string; customerPhone: string | null; partySize: number; quotedWaitMinutes: number | null; status: string; diningTableId: string | null; joinedAt: string; notifiedAt: string | null; seatedAt: string | null }>(`/waitlist/${id}`),

  update: (id: string, data: { partySize?: number; quotedWaitMinutes?: number; customerName?: string; customerPhone?: string }) =>
    api.put<void>(`/waitlist/${id}`, data),

  delete: (id: string) =>
    api.delete<void>(`/waitlist/${id}`),
};

export interface TenantMealBookingDto {
  id: string; memberName: string; memberPhone: string | null; contractEntityName: string;
  mealDate: string; mealType: string; menuItemName: string; quantity: number;
  status: string; createdAt: string;
}

export const mealBookingsApi = {
  listForDate: (date: string) =>
    api.get<TenantMealBookingDto[]>('/meal-booking/orders', { date }),
};

// ─── Dining Tables & Sections ──────────────────────────────────────
export interface DiningTableDto {
  id: string; label: string; seatCapacity: number; status: string;
  sectionId?: string | null; posX?: number | null; posY?: number | null; photoUrl?: string | null;
}
export interface DiningSectionDto { id: string; venueId: string; name: string; }
export interface ServerSectionAssignmentDto {
  id: string; diningSectionId: string; sectionName: string;
  staffMemberId: string; staffName: string; assignedDate: string;
}

export const diningTablesApi = {
  list: (venueId: string) =>
    api.get<DiningTableDto[]>('/dining-tables', { venueId }),

  get: (id: string) =>
    api.get<DiningTableDto>(`/dining-tables/${id}`),

  create: (data: { venueId: string; label: string; seatCapacity: number; sectionId?: string | null; posX?: number; posY?: number }) =>
    api.post<{ id: string }>('/dining-tables', data),

  update: (id: string, data: { label?: string; seatCapacity?: number; sectionId?: string | null; posX?: number; posY?: number }) =>
    api.put<void>(`/dining-tables/${id}`, data),

  uploadPhoto: (id: string, file: File) => {
    const form = new FormData();
    form.append('file', file);
    return api.postFormData<{ photoUrl: string }>(`/dining-tables/${id}/photos`, form);
  },

  deletePhoto: (id: string) =>
    api.delete<void>(`/dining-tables/${id}/photos`),

  updateStatus: (id: string, status: string) =>
    api.post<void>(`/dining-tables/${id}/status`, { status }),

  delete: (id: string) =>
    api.delete<void>(`/dining-tables/${id}`),

  combine: (venueId: string, diningTableIds: string[]) =>
    api.post<{ id: string; combinedCapacity: number }>('/dining-tables/combine', { venueId, diningTableIds }),

  releaseCombination: (combinationId: string) =>
    api.post<void>(`/dining-tables/combinations/${combinationId}/release`),
};

export const diningSectionsApi = {
  list: (venueId: string) => api.get<DiningSectionDto[]>('/dining-tables/sections', { venueId }),
  create: (venueId: string, name: string) => api.post<{ id: string }>('/dining-tables/sections', { venueId, name }),
  update: (id: string, name: string) => api.put<void>(`/dining-tables/sections/${id}`, { name }),
  delete: (id: string) => api.delete<void>(`/dining-tables/sections/${id}`),
  assignServer: (sectionId: string, staffMemberId: string, assignedDate: string) =>
    api.post<void>(`/dining-tables/sections/${sectionId}/assignments`, { staffMemberId, assignedDate }),
  listAssignments: (venueId: string, date: string) =>
    api.get<ServerSectionAssignmentDto[]>('/dining-tables/sections/assignments', { venueId, date }),
};

// ─── Tax Rates ─────────────────────────────────────────────────────
export interface TaxRateDto { id: string; category: string | null; ratePercentage: number; isActive: boolean; }

export const taxRatesApi = {
  list: (venueId: string) =>
    api.get<TaxRateDto[]>('/tax-rates', venueId ? { venueId } : undefined),

  get: (id: string) =>
    api.get<TaxRateDto>(`/tax-rates/${id}`),

  set: (venueId: string, category: string | null, ratePercentage: number) =>
    api.post<void>(`/tax-rates?${new URLSearchParams({ venueId }).toString()}`, { category, ratePercentage }),

  deactivate: (id: string) =>
    api.delete<void>(`/tax-rates/${id}`),

  update: (id: string, ratePercentage: number) =>
    api.put<void>(`/tax-rates/${id}`, { ratePercentage }),
};

// ─── Utility ───────────────────────────────────────────────────────
/** Strip undefined values from params objects so they don't become "undefined" in query strings */
function stripUndefined(obj?: Record<string, unknown>): Record<string, string> | undefined {
  if (!obj) return undefined;
  const result: Record<string, string> = {};
  for (const [key, value] of Object.entries(obj)) {
    if (value !== undefined && value !== null && value !== '') {
      result[key] = String(value);
    }
  }
  return Object.keys(result).length > 0 ? result : undefined;
}

// ─── Customers (CRM) ───────────────────────────────────────────────
export interface CustomerDto {
  id: string; firstName: string; lastName: string; email: string | null;
  phone: string | null; tags: string | null; lifetimeValue: number;
  visitCount: number; notes: string | null; createdAt: string;
  emailMarketingOptIn: boolean; emailMarketingConsentAt: string | null; emailMarketingConsentSource: string | null;
  smsMarketingOptIn: boolean; smsMarketingConsentAt: string | null; smsMarketingConsentSource: string | null;
}
export interface CustomerDetailDto extends CustomerDto {
  updatedAt: string;
  feedback: { id: string; rating: number; comment: string | null; orderId: string | null; createdAt: string }[];
}

export const customersApi = {
  list: (params?: { search?: string; tag?: string; page?: number; pageSize?: number }) =>
    api.getPaged<PagedResponse<CustomerDto>>('/customers', stripUndefined(params)),

  get: (id: string) =>
    api.get<CustomerDetailDto>(`/customers/${id}`),

  create: (data: { firstName: string; lastName: string; email?: string; phone?: string; tags?: string; notes?: string; emailMarketingOptIn?: boolean; smsMarketingOptIn?: boolean }) =>
    api.post<{ id: string }>('/customers', data),

  update: (id: string, data: { firstName?: string; lastName?: string; email?: string; phone?: string; tags?: string; notes?: string; emailMarketingOptIn?: boolean; smsMarketingOptIn?: boolean }) =>
    api.put<void>(`/customers/${id}`, data),

  delete: (id: string) =>
    api.delete<void>(`/customers/${id}`),

  submitFeedback: (id: string, data: { rating: number; comment?: string; orderId?: string }) =>
    api.post<{ id: string }>(`/customers/${id}/feedback`, data),
};

export interface CustomerCommunicationRecipientDto {
  selectionId: string;
  source: 'Crm' | 'Storefront';
  name: string;
  email: string | null;
  phone: string | null;
  emailMarketingOptIn: boolean;
  smsMarketingOptIn: boolean;
}

export interface CustomerCampaignDto {
  id: string;
  name: string;
  status: string;
  createdAt: string;
  completedAt: string | null;
  recipientCount: number;
  sentCount: number;
  failedCount: number;
  pendingCount: number;
}

export const customerCommunicationsApi = {
  recipients: (params?: { search?: string; source?: 'all' | 'crm' | 'storefront' }) =>
    api.get<CustomerCommunicationRecipientDto[]>('/customer-communications/recipients', stripUndefined(params)),

  campaigns: () =>
    api.get<CustomerCampaignDto[]>('/customer-communications/campaigns'),

  createCampaign: (data: {
    name: string;
    subject: string;
    body: string;
    channels: ('Email' | 'Sms')[];
    recipientIds?: string[];
  }) => api.post<{ campaignId: string; queuedDeliveries: number }>('/customer-communications/campaigns', data),
};

// ─── Loyalty ───────────────────────────────────────────────────────
export interface LoyaltyProgramDto {
  id: string; name: string; isActive: boolean; pointsPerDollar: number;
  pointsPerReward: number; rewardAmount: number; createdAt: string;
}
export interface LoyaltyAccountDto {
  id: string; customerId: string; customerName: string;
  pointsBalance: number; lifetimePointsEarned: number; lifetimePointsRedeemed: number;
}
export interface LoyaltyTransactionDto {
  id: string; type: string; points: number;
  referenceOrderId: string | null; notes: string | null; createdAt: string;
}

export const loyaltyApi = {
  listPrograms: (venueId: string) =>
    api.get<LoyaltyProgramDto[]>('/loyalty/programs', { venueId }),

  createProgram: (data: { venueId: string; name: string; pointsPerDollar: number; pointsPerReward: number; rewardAmount: number }) =>
    api.post<{ id: string }>('/loyalty/programs', data),

  listAccounts: (programId: string) =>
    api.get<LoyaltyAccountDto[]>(`/loyalty/programs/${programId}/accounts`),

  enroll: (programId: string, customerId: string) =>
    api.post<{ id: string }>(`/loyalty/programs/${programId}/enroll`, { customerId }),

  earnPoints: (accountId: string, orderTotal: number, orderId?: string) =>
    api.post<{ pointsEarned: number; newBalance: number }>(`/loyalty/accounts/${accountId}/earn`, { orderTotal, orderId }),

  redeemPoints: (accountId: string) =>
    api.post<{ pointsRedeemed: number; newBalance: number; rewardAmount: number }>(`/loyalty/accounts/${accountId}/redeem`),

  listTransactions: (accountId: string) =>
    api.get<LoyaltyTransactionDto[]>(`/loyalty/accounts/${accountId}/transactions`),
};

// ─── Gift Cards ────────────────────────────────────────────────────
export interface GiftCardDto {
  id: string; code: string; originalAmount: number; currentBalance: number;
  status: string; purchaserName: string | null; recipientName: string | null;
  expiresAt: string | null; createdAt: string;
}
export interface GiftCardDetailDto extends GiftCardDto {
  purchaserEmail: string | null; recipientEmail: string | null;
  message: string | null;
  transactions: { id: string; type: string; amount: number; balanceAfter: number; referenceOrderId: string | null; paymentMethod: string | null; journalEntryId: string | null; notes: string | null; createdAt: string }[];
}

export const giftCardsApi = {
  list: (venueId: string, status?: string) =>
    api.get<GiftCardDto[]>('/gift-cards', stripUndefined({ venueId, status })),

  get: (id: string) =>
    api.get<GiftCardDetailDto>(`/gift-cards/${id}`),

  create: (data: { venueId: string; amount: number; paymentMethod: 'cash' | 'bank_transfer'; purchaserName?: string; purchaserEmail?: string; recipientName?: string; recipientEmail?: string; message?: string; expiresAt?: string }) =>
    api.post<{ id: string; code: string; accountingPending: boolean; warning: string | null }>('/gift-cards', data),

  redeem: (code: string, amount: number, orderId?: string) =>
    api.post<{ amountCharged: number; remainingBalance: number; accountingPending: boolean; warning: string | null }>('/gift-cards/redeem', { code, amount, orderId }),

  refund: (id: string, amount: number, paymentMethod: 'cash' | 'bank_transfer', reference: string) =>
    api.post<{ accountingPending: boolean; warning: string | null }>(`/gift-cards/${id}/refund`, { amount, paymentMethod, reference }),

  void: (id: string) =>
    api.post<void>(`/gift-cards/${id}/void`),
};

// ─── Suppliers & Purchase Orders ───────────────────────────────────
export interface SupplierDto {
  id: string; name: string; contactName: string | null; email: string | null;
  phone: string | null; address: string | null; notes: string | null; isActive: boolean;
}
export interface PurchaseOrderDto {
  id: string; venueId: string; supplierId: string; supplierName: string;
  status: string; totalCost: number; expectedDeliveryDate: string;
  receivedAt: string | null; createdAt: string;
}
export interface PurchaseOrderDetailDto extends PurchaseOrderDto {
  notes: string | null;
  lines: { id: string; inventoryItemId: string; itemName: string; quantityOrdered: number; quantityReceived: number; unitCost: number; lineTotal: number }[];
}

export const suppliersApi = {
  listSuppliers: (activeOnly = true, params?: { page?: number; pageSize?: number }) =>
    api.getPaged<PagedResponse<SupplierDto>>('/suppliers', stripUndefined({ activeOnly, ...params })),

  getSupplier: (id: string) =>
    api.get<SupplierDto>(`/suppliers/${id}`),

  createSupplier: (data: { name: string; contactName?: string; email?: string; phone?: string; address?: string; notes?: string }) =>
    api.post<{ id: string }>('/suppliers', data),

  listPurchaseOrders: (params?: { venueId?: string; supplierId?: string; status?: string; page?: number; pageSize?: number }) =>
    api.getPaged<PagedResponse<PurchaseOrderDto>>('/suppliers/purchase-orders', stripUndefined(params)),

  getPurchaseOrder: (id: string) =>
    api.get<PurchaseOrderDetailDto>(`/suppliers/purchase-orders/${id}`),

  createPurchaseOrder: (data: { venueId: string; supplierId: string; expectedDeliveryDate: string; notes?: string; lines: { inventoryItemId: string; quantityOrdered: number; unitCost: number }[] }) =>
    api.post<{ id: string }>('/suppliers/purchase-orders', data),

  submitPurchaseOrder: (id: string) =>
    api.post<void>(`/suppliers/purchase-orders/${id}/submit`),

  receivePurchaseOrder: (id: string) =>
    api.post<void>(`/suppliers/purchase-orders/${id}/receive`),

  cancelPurchaseOrder: (id: string) =>
    api.post<void>(`/suppliers/purchase-orders/${id}/cancel`),
};

// ─── Deliveries ────────────────────────────────────────────────────
export interface DeliveryDto {
  id: string; orderId: string; orderNumber: string; status: string;
  deliveryAddress: string | null; driverName: string | null;
  deliveryLatitude: number | null; deliveryLongitude: number | null;
  riderLatitude: number | null; riderLongitude: number | null; riderLocationUpdatedAt: string | null;
  assignedDriverId: string | null; assignedRiderId: string | null; assignedAt: string | null;
  departedAt: string | null; deliveredAt: string | null;
  driverNotes: string | null; createdAt: string;
}

export interface DeliveryRiderTenantDto {
  id: string; name: string; subdomain: string; venues: string[];
}
export interface DeliveryRiderLinkDto {
  id: string; tenantId: string; tenantName: string; status: string;
  requestedAt: string; reviewedAt: string | null;
}
export interface DeliveryRiderRequestDto {
  id: string; riderName: string; email: string; phone: string; requestedAt: string;
}
export interface ApprovedDeliveryRiderDto {
  id: string; name: string; email: string; phone: string;
}
export interface RiderDeliveryDto {
  id: string; tenantId: string; tenantName: string; orderNumber: number;
  status: string; deliveryAddress: string | null;
  deliveryLatitude: number | null; deliveryLongitude: number | null;
  riderLatitude: number | null; riderLongitude: number | null; riderLocationUpdatedAt: string | null;
  createdAt: string;
}
export interface DeliveryRiderNotificationDto {
  id: string; title: string; body: string; isRead: boolean; createdAt: string;
}
export interface DeliveryRiderDashboardDto {
  trips: number; ordersLoading: number; ordersFulfilled: number; ordersPending: number;
  tenantLinks: DeliveryRiderLinkDto[]; deliveries: RiderDeliveryDto[];
  notifications: DeliveryRiderNotificationDto[];
}

export const deliveryRidersApi = {
  tenants: () =>
    api.get<DeliveryRiderTenantDto[]>('/riders/tenants'),

  register: (data: {
    email: string; password: string; firstName: string; lastName: string;
    phone: string; tenantIds: string[];
  }) =>
    api.postUnauthenticated<{ id: string; token: string; expiresAt: string }>('/riders/register', data),

  login: (email: string, password: string) =>
    api.postUnauthenticated<{ id: string; token: string; expiresAt: string }>('/riders/login', { email, password }),

  dashboard: () =>
    api.get<DeliveryRiderDashboardDto>('/riders/dashboard'),

  claim: (deliveryId: string, tenantId: string) =>
    api.post<void>(`/riders/deliveries/${deliveryId}/claim`, { tenantId }),

  updateStatus: (deliveryId: string, tenantId: string, status: string, driverNotes?: string) =>
    api.post<void>(`/riders/deliveries/${deliveryId}/status`, { tenantId, status, driverNotes }),

  updateLocation: (deliveryId: string, tenantId: string, latitude: number, longitude: number) =>
    api.post<void>(`/riders/deliveries/${deliveryId}/location`, { tenantId, latitude, longitude }),

  markNotificationRead: (notificationId: string) =>
    api.post<void>(`/riders/notifications/${notificationId}/read`),
};

export const deliveriesApi = {
  list: (venueId: string, params?: { status?: string; driverId?: string }) =>
    api.get<DeliveryDto[]>('/deliveries', stripUndefined({ venueId, ...params })),

  get: (id: string) =>
    api.get<DeliveryDto>(`/deliveries/${id}`),

  create: (data: { orderId: string; venueId: string; deliveryAddress?: string; latitude?: number; longitude?: number; riderId?: string }) =>
    api.post<{ id: string }>('/deliveries', data),

  assignDriver: (id: string, driverId: string) =>
    api.post<void>(`/deliveries/${id}/assign`, { driverId }),

  assignRider: (id: string, riderId: string) =>
    api.post<void>(`/deliveries/${id}/assign-rider`, { riderId }),

  approvedRiders: () =>
    api.get<ApprovedDeliveryRiderDto[]>('/deliveries/riders'),

  riderRequests: () =>
    api.get<DeliveryRiderRequestDto[]>('/deliveries/rider-links'),

  reviewRiderRequest: (linkId: string, approve: boolean) =>
    api.post<{ emailSent: boolean | null; emailError: string | null }>(`/deliveries/rider-links/${linkId}/review`, { approve }),

  updateStatus: (id: string, status: string, driverNotes?: string) =>
    api.post<void>(`/deliveries/${id}/status`, { status, driverNotes }),
};

// ─── Notifications (Phase 2) ───────────────────────────────────────
export interface InAppNotificationDto {
  id: string; category: string; title: string; body: string; dataJson: string;
  isRead: boolean; readAt: string | null; createdAt: string;
}
export interface InAppInboxPage { items: InAppNotificationDto[]; unreadCount: number; hasMore: boolean; }
export interface NotificationPreferenceDto { category: string; channel: 'Email' | 'Push' | 'InApp' | number; isEnabled: boolean; }
export interface PushDeviceDto { id: string; platform: string; provider: string; deviceLabel: string | null; isActive: boolean; lastSeenAt: string; }
export interface NotificationTemplateDto {
  id: string; templateKey: string; channel: 'Email' | 'Push' | 'InApp'; locale: string; version: number;
  isCurrent: boolean; isTenantOverride: boolean; subjectTemplate: string | null; bodyTemplate: string;
  category: string; tokens: string[]; updatedAt: string;
}

export const notificationsApi = {
  inbox: (params?: { skip?: number; take?: number; unreadOnly?: boolean }) =>
    api.get<InAppInboxPage>('/notifications', stripUndefined({
      skip: params?.skip?.toString(), take: params?.take?.toString(),
      unreadOnly: params?.unreadOnly ? 'true' : undefined,
    })),

  markRead: (id: string) => api.post<void>(`/notifications/${id}/read`),
  markAllRead: () => api.post<{ markedCount: number }>('/notifications/read-all'),
  remove: (id: string) => api.delete<void>(`/notifications/${id}`),

  publishAnnouncement: (title: string, body: string, recipientUserAccountIds: string[]) =>
    api.post<void>('/notifications/announcements', { title, body, recipientUserAccountIds }),

  registerDevice: (data: { platform: 'Ios' | 'Android' | 'Web'; provider: 'Fcm' | 'Apns'; token: string; deviceLabel?: string }) =>
    api.post<{ deviceId: string }>('/notifications/devices', data),
  deregisterDevice: (token: string) =>
    api.delete<void>(`/notifications/devices?token=${encodeURIComponent(token)}`),
  listDevices: () => api.get<PushDeviceDto[]>('/notifications/devices'),

  getPreferences: () => api.get<NotificationPreferenceDto[]>('/notifications/preferences'),
  setPreference: (category: string, channel: 'Email' | 'Push' | 'InApp' | number, isEnabled: boolean) =>
    api.put<void>('/notifications/preferences', { category, channel, isEnabled }),
};

export const notificationTemplatesApi = {
  listEffective: () => api.get<NotificationTemplateDto[]>('/notification-templates'),
  history: (templateKey: string, channel: string, locale = 'en') =>
    api.get<NotificationTemplateDto[]>('/notification-templates/history', { templateKey, channel, locale }),
  save: (data: { templateKey: string; channel: string; locale: string; subjectTemplate?: string; bodyTemplate: string; category: string }) =>
    api.post<{ templateId: string }>('/notification-templates', data),
  removeOverride: (templateKey: string, channel: string, locale: string) =>
    api.delete<void>(`/notification-templates?templateKey=${encodeURIComponent(templateKey)}&channel=${channel}&locale=${locale}`),
  preview: (id: string, sampleData: Record<string, string>) =>
    api.post<{ subject: string | null; body: string }>(`/notification-templates/${id}/preview`, { sampleData }),
  sendTest: (id: string, sampleData: Record<string, string>, recipient?: string) =>
    api.post<{ channel: string; recipient: string; delivered: boolean; warnings?: string[]; message?: string }>(`/notification-templates/${id}/send-test`, { sampleData, recipient }),
};

// ─── Tenant integrations and billing ──────────────────────────────
export interface ApiKeyDto {
  id: string;
  name: string;
  role: string;
  isActive: boolean;
  expiresAt: string | null;
  lastUsedAt: string | null;
  createdAt: string;
}

export const apiKeysApi = {
  list: () => api.get<ApiKeyDto[]>('/api-keys'),
  create: (data: { name: string; role: 'Owner' | 'Manager' | 'Staff'; expiresAt: string | null }) =>
    api.post<{ id: string; name: string; role: string; expiresAt: string | null; key: string }>('/api-keys', data),
  revoke: (id: string) => api.post<void>(`/api-keys/${id}/revoke`),
  delete: (id: string) => api.delete<void>(`/api-keys/${id}`),
};

export interface StorefrontChannelConnectionDto {
  id: string;
  venueId: string;
  provider: string;
  providerName: string;
  externalAccountId: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface StorefrontChannelProviderDto {
  provider: string;
  name: string;
  endpointConfigured: boolean;
  configurationMessage: string | null;
  connection: StorefrontChannelConnectionDto | null;
}

export interface StorefrontChannelReviewDto {
  id: string;
  connectionId: string;
  venueId: string;
  provider: string;
  providerName: string;
  menuItemId: string;
  operation: 'upsert' | 'delete';
  snapshotJson: string;
  status: 'pending_review' | 'queued' | 'rejected' | 'syncing' | 'synced' | 'failed';
  lastError: string | null;
  createdAt: string;
  reviewedAt: string | null;
  syncedAt: string | null;
}

export interface StorefrontChannelInboundOrderDto {
  id: string;
  connectionId: string;
  venueId: string;
  provider: string;
  externalOrderId: string;
  status: 'received' | 'processing' | 'imported' | 'failed';
  localOrderId: string | null;
  lastError: string | null;
  createdAt: string;
  processedAt: string | null;
}

export const storefrontChannelSyncApi = {
  channels: (venueId?: string) =>
    api.get<StorefrontChannelProviderDto[]>('/storefront/channels', stripUndefined({ venueId })),
  configure: (data: { venueId: string; provider: string; externalAccountId: string; accessToken: string }) =>
    api.post<StorefrontChannelConnectionDto>('/storefront/channels/connections', data),
  disconnect: (id: string) =>
    api.delete<void>(`/storefront/channels/connections/${id}`),
  rotateWebhookSecret: (id: string) =>
    api.post<{ webhookPath: string; webhookSecret: string }>(`/storefront/channels/connections/${id}/webhook-secret`, {}),
  reviews: (venueId?: string) =>
    api.get<StorefrontChannelReviewDto[]>('/storefront/channels/reviews', stripUndefined({ venueId })),
  inboundOrders: (venueId?: string) =>
    api.get<StorefrontChannelInboundOrderDto[]>('/storefront/channels/inbound-orders', stripUndefined({ venueId })),
  retryInboundOrder: (id: string) =>
    api.post<{ status: string }>(`/storefront/channels/inbound-orders/${id}/retry`, {}),
  approve: (id: string) =>
    api.post<{ status: string }>(`/storefront/channels/reviews/${id}/approve`, {}),
  reject: (id: string) =>
    api.post<{ status: string }>(`/storefront/channels/reviews/${id}/reject`, {}),
  retry: (id: string) =>
    api.post<{ status: string }>(`/storefront/channels/reviews/${id}/retry`, {}),
};

export interface WebhookSubscriptionDto {
  id: string;
  url: string;
  eventTypes: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface WebhookDeliveryAttemptDto {
  id: string;
  outboxEventId: string;
  eventType: string;
  success: boolean;
  responseStatusCode: number | null;
  error: string | null;
  attemptedAt: string;
  requestHeadersJson?: string | null;
  requestBodySnippet?: string | null;
  responseBodySnippet?: string | null;
  durationMs?: number | null;
}

export const webhooksApi = {
  list: () => api.get<WebhookSubscriptionDto[]>('/webhooks'),
  create: (data: { url: string; eventTypes: string }) =>
    api.post<WebhookSubscriptionDto & { secret: string }>('/webhooks', data),
  update: (id: string, data: { url?: string; eventTypes?: string; isActive?: boolean }) =>
    api.put<void>(`/webhooks/${id}`, data),
  delete: (id: string) => api.delete<void>(`/webhooks/${id}`),
  deliveries: (id: string, page = 1, pageSize = 20) =>
    api.getPaged<PagedResponse<WebhookDeliveryAttemptDto>>(`/webhooks/${id}/deliveries`, {
      page: String(page),
      pageSize: String(pageSize),
    }),
};

export interface TenantPaymentAccountDto {
  id: string;
  tenantId: string;
  provider: string;
  collectionAccountId: string | null;
  collectionBalance: number;
  collectionAvailableBalance: number | null;
  collectionCurrency: string;
  payoutAccountId: string | null;
  payoutBalance: number;
  payoutAvailableBalance: number | null;
  payoutCurrency: string;
  lastSyncedAt: string | null;
  payoutPartnerCode: string | null;
  payoutAccountType: string | null;
  payoutAccountName: string | null;
  payoutAccountNumberMasked: string | null;
  settlementMode: 'immediate' | 'accumulate';
  settlementAdminApproved: boolean;
}

interface TenantPaymentAccountResponseDto {
  configured: boolean;
  account: TenantPaymentAccountDto | null;
  message: string | null;
}

export interface TenantPaymentTransferDto {
  id: string;
  amount: number;
  currency: string;
  fromAccountType: string;
  toAccountType: string;
  providerReference: string | null;
  status: string;
  failureReason: string | null;
  initiatedBy: string;
  createdAt: string;
  completedAt: string | null;
}

export interface EganowPartnerDto {
  paypartnerCode: string;
  transType: string;
  name: string | null;
}

export interface TenantPaymentBeneficiaryDto {
  id: string;
  category: string;
  label: string;
  paypartnerCode: string;
  accountType: string;
  accountName: string;
  accountNumberMasked: string;
  currency: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
  staffMemberId?: string | null;
}

export interface TenantPaymentPayoutDto {
  id: string;
  venueId: string | null;
  beneficiaryId: string | null;
  transactionId: string;
  eganowReferenceNo: string | null;
  paypartnerCode: string;
  accountType: string;
  accountName: string;
  accountNumberMasked: string;
  amount: number;
  currency: string;
  narration: string | null;
  status: string;
  failureReason: string | null;
  initiatedBy: string;
  createdAt: string;
  completedAt: string | null;
}

export interface TenantPaymentSettlementDto {
  id: string;
  paymentId: string;
  amount: number;
  currency: string;
  status: string;
  transferReference: string | null;
  payoutId: string | null;
  failureReason: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface TenantPaymentAccountMappingDto {
  id: string;
  collectionAssetAccountId: string;
  collectionCounterAccountId: string;
  payoutAssetAccountId: string;
  payoutCounterAccountId: string;
  refundAccountId: string;
  providerFeeExpenseAccountId: string;
  salesRevenueAccountId: string | null;
  salesTaxLiabilityAccountId: string | null;
  tipsPayableAccountId: string | null;
  salesDiscountAccountId: string | null;
  inventoryAssetAccountId: string | null;
  costOfGoodsSoldAccountId: string | null;
  cashTenderAccountId: string | null;
  bankTenderAccountId: string | null;
  reservationDepositLiabilityAccountId: string | null;
  giftCardLiabilityAccountId: string | null;
  updatedAt: string;
}

export interface MealBookingAccountingMappingDto {
  collectionAccountId: string | null;
  prepaidLiabilityAccountId: string | null;
  receivableAccountId: string | null;
  mealRevenueAccountId: string | null;
  updatedAt: string | null;
}

export const tenantPaymentAccountsApi = {
  get: async () => {
    const response = await api.get<TenantPaymentAccountResponseDto>('/payment-accounts');
    return response.account;
  },
  sync: () => api.post<TenantPaymentAccountDto>('/payment-accounts/sync'),
  transfer: (data: { amount: number; fromAccountType: string; toAccountType: string }) =>
    api.post<TenantPaymentTransferDto>('/payment-accounts/transfer', data),
  transfers: (limit = 50) =>
    api.get<TenantPaymentTransferDto[]>('/payment-accounts/transfers', { limit: String(limit) }),
  payoutPartners: () => api.get<EganowPartnerDto[]>('/payment-accounts/partners'),
  collectionPayoutPartners: () => api.get<EganowPartnerDto[]>('/payment-accounts/collection-payout-partners'),
  beneficiaries: () => api.get<TenantPaymentBeneficiaryDto[]>('/payment-accounts/beneficiaries'),
  createBeneficiary: (data: {
    category: string;
    label: string;
    partnerCode: string;
    accountType: string;
    accountName: string;
    accountNumber: string;
    currency: string;
  }) => api.post<TenantPaymentBeneficiaryDto>('/payment-accounts/beneficiaries', data),
  updateBeneficiary: (id: string, data: {
    category: string;
    label: string;
    partnerCode: string;
    accountType: string;
    accountName: string;
    accountNumber: string;
    currency: string;
  }) => api.put<TenantPaymentBeneficiaryDto>(`/payment-accounts/beneficiaries/${id}`, data),
  setBeneficiaryActive: (id: string, isActive: boolean) =>
    api.put<void>(`/payment-accounts/beneficiaries/${id}/active`, { isActive }),
  payouts: (limit = 50) =>
    api.get<TenantPaymentPayoutDto[]>('/payment-accounts/payouts', { limit: String(limit) }),
  settlements: (limit = 50) =>
    api.get<TenantPaymentSettlementDto[]>('/payment-accounts/settlements', { limit: String(limit) }),
  initiatePayout: (data: { idempotencyKey: string; amount: number; narration?: string | null; venueId: string; beneficiaryId?: string }) =>
    api.post<TenantPaymentPayoutDto>('/payment-accounts/payouts', data),
  refreshPayout: (id: string) =>
    api.post<TenantPaymentPayoutDto>(`/payment-accounts/payouts/${id}/refresh`),
  accountingMapping: () => api.get<TenantPaymentAccountMappingDto | null>('/payment-accounts/accounting-mapping'),
  updateAccountingMapping: (data: Omit<TenantPaymentAccountMappingDto, 'id' | 'updatedAt'>) =>
    api.put<TenantPaymentAccountMappingDto>('/payment-accounts/accounting-mapping', data),
  mealBookingAccountingMapping: () =>
    api.get<MealBookingAccountingMappingDto>('/payment-accounts/meal-booking-accounting-mapping'),
  updateMealBookingAccountingMapping: (data: Omit<MealBookingAccountingMappingDto, 'updatedAt'>) =>
    api.put<MealBookingAccountingMappingDto>('/payment-accounts/meal-booking-accounting-mapping', data),
  reconcileAccounting: () =>
    api.post<{ journalsCreated: number; errors: string[] }>('/payment-accounts/accounting/reconcile'),
};

export interface SubscriptionPlanDto {
  id: string;
  planKey: string;
  displayName: string;
  description: string | null;
  monthlyPrice: number | null;
  annualPrice: number | null;
  planType: 'paid' | 'free';
  trialDays: number | null;
  discountType: 'none' | 'percentage' | 'fixed';
  discountValue: number | null;
  currency: string;
  maxVenues: number | null;
  maxStaff: number | null;
  moduleKeys?: string[];
  bundleKeys?: string[];
}

export interface TenantSubscriptionDto {
  id: string;
  tenantId: string;
  tenantName: string;
  subdomain: string;
  planKey: string;
  planName: string;
  status: string;
  billingCycle: string;
  amount: number;
  currency: string;
  currentPeriodStart: string;
  currentPeriodEnd: string;
  cancelledAt: string | null;
  lastPaymentAt: string | null;
  tenantPaymentMethod: string | null;
  tenantPaymentPhone: string | null;
  tenantPaymentNetwork?: string | null;
  createdAt: string;
  autoRenew: boolean;
  supportsAutoRenew?: boolean;
  planType: 'paid' | 'free';
  cancelAtPeriodEnd: boolean;
  pendingPlanName: string | null;
  pendingBillingCycle: string | null;
  pendingPlanType: 'paid' | 'free' | null;
}

export interface SubscriptionInvoiceDto {
  id: string;
  subscriptionId: string;
  tenantId: string;
  amount: number;
  currency: string;
  status: string;
  paymentReference: string | null;
  paymentMethod: string | null;
  failureReason: string | null;
  dueDate: string;
  paidAt: string | null;
  createdAt: string;
  provider?: string;
  providerReference?: string | null;
  paymentPhone?: string | null;
  paymentNetwork?: string | null;
  gatewayConfigId?: string | null;
  manualReconciledAt?: string | null;
  manualReconciledBy?: string | null;
  manualReconciliationReference?: string | null;
}

export interface TenantSubscriptionPaymentOptionsDto {
  provider: string;
  supportsEganowPayout: boolean;
  supportsMobileMoney: boolean;
  supportsHostedCardCheckout: boolean;
  supportsAutoRenew: boolean;
  partners: { code: string; accountType: string; name: string | null }[];
}

export interface PlatformModuleDto {
  id: string; moduleKey: string; displayName: string; description: string | null;
  category: string; isAddon: boolean; defaultMonthlyPrice: number | null; defaultAnnualPrice: number | null;
  currency: string; usageUnit: string | null; isActive: boolean; sortOrder: number;
}
export interface TenantAvailableAddonDto {
  moduleKey: string; displayName: string; description: string | null;
  monthlyPrice: number | null; annualPrice: number | null; currency: string; usageUnit: string | null;
}
export interface TenantModuleSubscriptionDto {
  id: string; tenantId: string; moduleKey: string; moduleName: string;
  status: string; source: string; billingCycle: string | null; amount: number; currency: string;
  startsAt: string; endsAt: string | null;
}
export interface TenantAddonRequestDto {
  id: string; tenantId: string; tenantName: string; moduleKey: string; moduleName: string;
  reason: string | null; status: string; reviewedBy: string | null; reviewedAt: string | null; createdAt: string;
}
export interface TenantAddonCatalogDto {
  availableAddons: TenantAvailableAddonDto[];
  activeAddons: TenantModuleSubscriptionDto[];
  requests: TenantAddonRequestDto[];
  requestableModules: TenantAvailableAddonDto[];
}
export interface TenantEntitlementDto { moduleKey: string; displayName: string; category: string; isAddon: boolean; source: string; status: string; }
export interface TenantEntitlementsResponse { tenantId: string; planKey: string | null; subscriptionStatus: string | null; legacyAllowAll: boolean; entitlementUiMode?: 'hide' | 'lock'; strictEnforcement?: boolean; usageBillingMode?: 'tracked_only' | 'bill_overage'; publicStorefrontBypass?: boolean; entitlements: TenantEntitlementDto[]; }
export interface TenantUsageSummaryDto { meterKey: string; displayName: string; unit: string; aggregation: string; moduleKey: string | null; quantity: number; periodStart: string; periodEnd: string; }

export const tenantSubscriptionApi = {
  plans: () => api.get<SubscriptionPlanDto[]>('/subscription/plans'),
  paymentPartners: () => api.get<TenantSubscriptionPaymentOptionsDto>('/subscription/payment-partners'),
  get: async () => (await api.get<TenantSubscriptionDto | null>('/subscription')) ?? null,
  invoices: () => api.get<SubscriptionInvoiceDto[]>('/subscription/invoices'),
  entitlements: () => api.get<TenantEntitlementsResponse>('/subscription/entitlements'),
  modules: () => api.get<PlatformModuleDto[]>('/subscription/modules'),
  addons: () => api.get<TenantAddonCatalogDto>('/subscription/addons'),
  addAddon: (moduleKey: string) => api.post<{ message: string }>(`/subscription/addons/${encodeURIComponent(moduleKey)}`),
  requestAddon: (moduleKey: string, reason: string | null) =>
    api.post<{ message: string }>('/subscription/addon-requests', { moduleKey, reason }),
  usage: (periodStart?: string, periodEnd?: string) => api.get<TenantUsageSummaryDto[]>('/subscription/usage', {
    ...(periodStart ? { periodStart } : {}),
    ...(periodEnd ? { periodEnd } : {}),
  }),
  subscribe: (data: {
    tenantId: string;
    planId: string;
    billingCycle: 'monthly' | 'annual';
    paymentMethod: string;
    paymentPhone: string | null;
    paymentNetwork: string | null;
    autoRenew: boolean;
    paymentEmail?: string | null;
    startTrial?: boolean;
  }) => api.post<{ message: string; subscriptionId: string; status: string; paymentUrl?: string | null }>('/subscription', data),
  setAutoRenew: (autoRenew: boolean) =>
    api.put<{ message: string }>('/subscription/auto-renew', { autoRenew }),
  schedulePlanChange: (data: { planId: string; billingCycle: 'monthly' | 'annual' }) =>
    api.put<{ message: string }>('/subscription/plan-change', data),
  cancelPlanChange: () => api.delete<{ message: string }>('/subscription/plan-change'),
  setCancellation: (cancelAtPeriodEnd: boolean) =>
    api.put<{ message: string }>('/subscription/cancellation', { cancelAtPeriodEnd }),
  renew: (data: {
    paymentMethod: string;
    paymentPhone: string | null;
    paymentNetwork: string | null;
    paymentEmail: string | null;
  }) => api.post<{ message: string; status?: string; paymentUrl?: string | null }>('/subscription/renew', data),
};

// ─── Finance ──────────────────────────────────────────────────────
export interface FinanceAccountDto {
  id: string;
  venueId: string | null;
  code: string;
  name: string;
  accountType: string;
  normalBalance: string;
  parentId: string | null;
  isActive: boolean;
}

export interface FinancePeriodDto {
  id: string;
  venueId: string | null;
  periodStart: string;
  periodEnd: string;
  status: string;
  closedAt: string | null;
  closedByUserId: string | null;
  reopenedAt: string | null;
  reopenedByUserId: string | null;
  lastReopenReason: string | null;
}

export interface FinanceJournalDto {
  id: string;
  journalDate: string;
  venueId: string | null;
  sourceType: string;
  sourceId: string | null;
  description: string | null;
  status: string;
  currencyCode: string | null;
  postedAt: string | null;
  createdAt: string;
  reversalOfId: string | null;
}

export interface FinanceJournalPage {
  items: FinanceJournalDto[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface FinanceJournalDetail extends FinanceJournalDto {
  idempotencyKey: string | null;
  lines: {
    id: string;
    accountId: string;
    accountCode: string;
    accountName: string;
    debit: number;
    credit: number;
    memo: string | null;
    transactionCurrencyCode: string | null;
    transactionAmount: number | null;
  }[];
}

export interface FinanceInvoiceDto {
  id: string;
  customerId?: string;
  supplierId?: string;
  purchaseOrderId?: string | null;
  venueId: string | null;
  invoiceNumber: string | null;
  currencyCode: string;
  invoiceDate: string;
  accountingBasis?: string | null;
  invoiceFxRate?: number | null;
  subtotal: number;
  tax: number;
  total: number;
  balance: number;
  baseTotal?: number | null;
  baseBalance?: number | null;
  status: string;
  dueDate: string | null;
  journalEntryId: string | null;
  payableAccountId?: string | null;
  expenseAccountId?: string | null;
  taxAccountId?: string | null;
  receivableAccountId?: string | null;
  revenueAccountId?: string | null;
  receipts?: {
    id: string;
    amount: number;
    currencyCode: string;
    settlementAmount: number | null;
    settlementCurrencyCode: string | null;
    invoiceSettlementFxRate?: number | null;
    baseAmount: number | null;
    carryingBaseAmount: number | null;
    paymentMethod: string | null;
    reference: string | null;
    receivedAt?: string;
    paidAt?: string;
    journalEntryId: string | null;
  }[];
}

export interface FinanceBankAccountDto {
  id: string;
  venueId: string | null;
  glAccountId: string | null;
  name: string;
  accountNumberMask: string | null;
  currencyCode: string;
  openingBalance: number;
  isActive: boolean;
}

export interface FinanceBankReconciliationDto {
  id: string;
  bankAccountId: string;
  statementFrom: string;
  statementTo: string;
  openingBalance: number;
  closingBalance: number;
  status: string;
  createdAt: string;
  completedAt: string | null;
  completedByUserId: string | null;
  transactions?: {
    id: string;
    transactionDate: string;
    description: string | null;
    amount: number;
    externalReference: string | null;
    matchedJournalLineId: string | null;
    reconciledAt: string | null;
  }[];
}

export interface TrialBalanceDto {
  from: string;
  to: string;
  lines: {
    accountId: string;
    code: string;
    name: string;
    accountType: string;
    debit: number;
    credit: number;
  }[];
  totalDebit: number;
  totalCredit: number;
}

export interface FinanceSettingsDto {
  baseCurrencyCode: string;
  accountingBasis: string;
  fiscalYearStartMonth: number;
  fiscalYearStartDay: number;
  realizedFxGainAccountId: string | null;
  realizedFxLossAccountId: string | null;
  purchaseOrderReceiveFinanceMode?: 'Manual' | 'AutoDraftAp';
  verifiedPaymentPostingMode: 'AutoPost' | 'DraftForReview';
}

export interface FinanceExchangeRateDto {
  id: string;
  sourceCurrencyCode: string;
  targetCurrencyCode: string;
  rate: number;
  effectiveFrom: string;
  status: string;
  rateSource: string;
  createdByUserId: string;
  reviewedByUserId: string | null;
  reviewedAt: string | null;
  reviewNote: string | null;
  createdAt: string;
}

export const financeApi = {
  settings: () => api.get<FinanceSettingsDto>('/finance/settings'),
  updateSettings: (data: FinanceSettingsDto) => api.put<{ id: string; alreadyApplied: boolean }>('/finance/settings', data),
  currencies: () => api.get<{ code: string; name: string; minorUnits: string }[]>('/finance/currencies'),
  exchangeRates: (status?: string) =>
    api.get<FinanceExchangeRateDto[]>('/finance/exchange-rates', stripUndefined({ status })),
  createExchangeRate: (data: {
    sourceCurrencyCode: string;
    targetCurrencyCode: string;
    rate: number;
    effectiveFrom: string;
    rateSource: string;
  }) => api.post<{ id: string; status: string }>('/finance/exchange-rates', data),
  approveExchangeRate: (id: string, note?: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/finance/exchange-rates/${id}/approve`, { note }),
  rejectExchangeRate: (id: string, note?: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/finance/exchange-rates/${id}/reject`, { note }),
  accounts: (venueId?: string) =>
    api.get<FinanceAccountDto[]>('/finance/accounts', stripUndefined({ venueId })),
  createAccount: (data: {
    venueId: string | null;
    code: string;
    name: string;
    accountType: string;
    normalBalance: string;
    parentId: string | null;
  }) => api.post<{ id: string }>('/finance/accounts', data),
  setAccountActive: (id: string, isActive: boolean) =>
    api.patch<void>(`/finance/accounts/${id}/active`, { isActive }),
  periods: () => api.get<FinancePeriodDto[]>('/finance/periods'),
  createPeriod: (periodStart: string, periodEnd: string, venueId: string | null) =>
    api.post<{ id: string }>('/finance/periods', { periodStart, periodEnd, venueId }),
  closePeriod: (id: string) => api.post<{ id: string }>('/finance/periods/' + id + '/close'),
  lockPeriod: (id: string) => api.post<{ id: string }>('/finance/periods/' + id + '/lock'),
  reopenPeriod: (id: string, reason: string) =>
    api.post<{ id: string }>('/finance/periods/' + id + '/reopen', { reason }),
  journals: (params?: { from?: string; to?: string; venueId?: string; status?: string; page?: number; pageSize?: number }) =>
    api.getPaged<FinanceJournalPage>('/finance/journals', stripUndefined(params)),
  journal: (id: string) => api.get<FinanceJournalDetail>(`/finance/journals/${id}`),
  createJournalDraft: (data: {
    idempotencyKey: string;
    journalDate: string;
    venueId: string | null;
    description: string | null;
    lines: { accountId: string; debit: number; credit: number; memo: string | null }[];
  }) => api.post<{ id: string; status?: string; alreadyApplied?: boolean }>('/finance/journals', data),
  postJournal: (id: string) => api.post<{ id: string; alreadyApplied: boolean }>(`/finance/journals/${id}/post`),
  deleteJournalDraft: (id: string) => api.delete<void>(`/finance/journals/${id}`),
  reverseJournal: (id: string, data: { idempotencyKey: string; reversalDate: string; reason: string }) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/finance/journals/${id}/reverse`, data),
  trialBalance: (from: string, to: string, venueId?: string) =>
    api.get<TrialBalanceDto>('/finance/reports/trial-balance', stripUndefined({ from, to, venueId })),
  arInvoices: (status?: string) =>
    api.get<FinanceInvoiceDto[]>('/finance/ar/invoices', stripUndefined({ status })),
  arInvoice: (id: string) => api.get<FinanceInvoiceDto>(`/finance/ar/invoices/${id}`),
  createArInvoice: (data: {
    idempotencyKey: string; customerId: string; venueId: string | null; invoiceNumber: string;
    currencyCode: string; invoiceDate: string; subtotal: number; tax: number;
    receivableAccountId: string | null; revenueAccountId: string; taxAccountId: string | null;
    dueDate: string | null; memo: string | null;
  }) => api.post<{ id: string; alreadyApplied?: boolean }>('/finance/ar/invoices', data),
  receiveArPayment: (id: string, data: {
    idempotencyKey: string; bankAccountId: string; invoiceAmount: number; amount: number; transactionDate: string;
    paymentMethod: string | null; reference: string | null;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/finance/ar/invoices/${id}/receipts`, data),
  apInvoices: (status?: string) =>
    api.get<FinanceInvoiceDto[]>('/finance/ap/invoices', stripUndefined({ status })),
  apInvoice: (id: string) => api.get<FinanceInvoiceDto>(`/finance/ap/invoices/${id}`),
  createApInvoice: (data: {
    idempotencyKey: string; supplierId: string; venueId: string | null; invoiceNumber: string;
    currencyCode: string; invoiceDate: string; subtotal: number; tax: number;
    payableAccountId: string | null; expenseAccountId: string; taxAccountId: string | null;
    dueDate: string | null; memo: string | null; purchaseOrderId?: string | null;
  }) => api.post<{ id: string; alreadyApplied?: boolean }>('/finance/ap/invoices', data),
  updateDraftApInvoice: (id: string, data: {
    supplierId: string; venueId: string | null; invoiceNumber: string;
    currencyCode: string; invoiceDate: string; subtotal: number; tax: number;
    payableAccountId: string | null; expenseAccountId: string; taxAccountId: string | null;
    dueDate: string | null; memo: string | null; purchaseOrderId?: string | null;
  }) => api.put<{ id: string }>(`/finance/ap/invoices/${id}/draft`, data),
  postDraftApInvoice: (id: string) => api.post<{ id: string }>(`/finance/ap/invoices/${id}/post`, {}),
  payApInvoice: (id: string, data: {
    idempotencyKey: string; bankAccountId: string; invoiceAmount: number; amount: number; transactionDate: string;
    paymentMethod: string | null; reference: string | null;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/finance/ap/invoices/${id}/payments`, data),
  bankAccounts: () => api.get<FinanceBankAccountDto[]>('/finance/bank-accounts'),
  createBankAccount: (data: {
    venueId: string | null; glAccountId: string; name: string; accountNumberMask: string | null;
    currencyCode: string; openingBalance: number;
  }) => api.post<{ id: string }>('/finance/bank-accounts', data),
  bankReconciliations: (bankAccountId?: string) =>
    api.get<FinanceBankReconciliationDto[]>('/finance/bank-reconciliations', stripUndefined({ bankAccountId })),
  createBankReconciliation: (data: {
    bankAccountId: string; statementFrom: string; statementTo: string;
    openingBalance: number; closingBalance: number;
  }) => api.post<{ id: string }>('/finance/bank-reconciliations', data),
  bankReconciliation: (id: string) =>
    api.get<FinanceBankReconciliationDto>(`/finance/bank-reconciliations/${id}`),
  importBankTransaction: (id: string, data: {
    idempotencyKey: string; transactionDate: string; description: string | null;
    amount: number; externalReference: string | null;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/finance/bank-reconciliations/${id}/transactions`, data),
  bankTransactionMatchOptions: (id: string) =>
    api.get<{
      id: string; journalDate: string; description: string | null; code: string; name: string;
      debit: number; credit: number; transactionCurrencyCode: string | null; transactionAmount: number | null;
    }[]>(`/finance/bank-transactions/${id}/match-options`),
  matchBankTransaction: (id: string, journalLineId: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/finance/bank-transactions/${id}/match`, { journalLineId }),
  completeBankReconciliation: (id: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/finance/bank-reconciliations/${id}/complete`),
};

// ─── Hotel PMS ─────────────────────────────────────────────────────
export interface HotelRoomTypeDto {
  id: string; venueId: string; name: string; baseRate: number;
  currencyCode: string; capacity: number; amenitiesJson: string; isActive: boolean;
  overbookingLimitPercent?: number;
}
export interface HotelRoomDto {
  id: string; venueId: string; roomTypeId: string; roomTypeName: string;
  roomNumber: string; floor: string | null; status: string; featuresJson: string; photoUrl: string | null;
}
export interface HotelGuestDto {
  id: string; firstName: string; lastName: string; email: string | null;
  phone: string | null; identityDocumentType: string | null;
  identityDocumentLast4: string | null; nationality: string | null;
  preferencesJson?: string; corporateAccountId?: string | null;
  corporateAccountName?: string | null; createdAt: string;
}
export interface HotelCorporateAccountDto {
  id: string; code: string; name: string; billingEmail: string | null; customerId: string | null;
}
export interface HotelReservationGroupDto {
  id: string; venueId: string; code: string; name: string;
  organizerGuestId: string | null; organizerName: string | null; reservationCount: number;
}
export interface HotelRoomAvailabilityDto {
  roomId: string; roomNumber: string; roomTypeName: string; roomTypeId?: string | null;
  nightlyRate: number; currencyCode: string; capacity: number; ratePlanId?: string | null; stayTotal?: number | null;
  isOverbookedSlot?: boolean; overbookedCount?: number; overbookingLimit?: number; photoUrl?: string | null;
  depositRequiredAmount?: number; depositDueDate?: string | null;
}
export interface HotelReservationDto {
  id: string; venueId: string; guestId: string; guestFirstName?: string | null;
  guestLastName?: string | null; roomId: string | null; roomTypeId?: string | null;
  roomTypeName?: string | null; roomNumber?: string | null;
  status: string; checkIn: string; checkOut: string; adults: number; children: number;
  currencyCode: string; roomRate: number; balance: number; createdAt: string;
  ratePlanId?: string | null; reservationGroupId?: string | null; rateSnapshotJson?: string | null;
  depositRequiredAmount?: number; depositCollectedAmount?: number; depositDueDate?: string | null;
  cancellationFeeAmount?: number;
  folioId?: string | null;
  checkedInAt?: string | null; checkedOutAt?: string | null;
  cancelledAt?: string | null; noShowAt?: string | null;
  guest?: Pick<HotelGuestDto, 'firstName' | 'lastName' | 'email' | 'phone'>;
  folio?: { id: string; currencyCode: string; balance: number; status: string } | null;
}
export interface HotelRatePlanDto {
  id: string; venueId: string; code: string; name: string; currencyCode: string;
  cancellationPolicyJson: string | null; depositPolicyJson?: string | null;
  effectiveFrom: string; effectiveTo: string | null; isActive: boolean;
}
export interface HotelSeasonalRateDto {
  id: string; ratePlanId: string; roomTypeId: string; roomTypeName: string;
  effectiveFrom: string; effectiveTo: string; nightlyRate: number;
  currencyCode: string; minimumNights: number;
}
export interface HotelChargeCodeDto {
  id: string; venueId: string; glAccountId: string; accountCode: string; accountName: string;
  code: string; name: string; category: string; isTaxable: boolean;
  requiresApprovalForAdjustment: boolean; isActive: boolean;
}
export interface HotelDepositAccountingMappingDto {
  venueId: string; assetAccountId: string; depositLiabilityChargeCodeId: string; updatedAt: string;
}
export interface HotelDepositAccountingSetupDto {
  venueId: string; mapping: HotelDepositAccountingMappingDto | null; suggestedAssetAccountId: string | null;
}
export interface HotelChargeRuleDto {
  id: string; chargeCodeId: string; chargeCode: string; ruleType: string;
  calculationType: string; calculationBasis: string; rate: number; effectiveFrom: string;
  effectiveTo: string | null; isInclusive: boolean; isActive: boolean; sequence: number;
}
export interface HousekeepingTaskDto {
  id: string; roomId: string; roomNumber: string; status: string; priority: string;
  dueAt: string | null; startedAt: string | null; completedAt: string | null;
  sourceReservationId: string | null; assignedTo: string | null;
}
export interface HotelFolioChargeDto {
  id: string; folioWindowId: string; chargeCodeId: string | null; description: string;
  chargeType: string; amount: number; businessDate: string | null;
  adjustmentReason: string | null; approvedByUserId: string | null;
  voidedAt: string | null; voidReason: string | null; postedAt: string;
}
export interface HotelFolioPaymentDto {
  id: string; folioWindowId: string; amount: number; currencyCode: string;
  paymentMethod: string; status: string; isDeposit: boolean; createdAt: string;
  refundedAmount: number; appliedDepositAmount: number;
}
export interface HotelFolioAdjustmentDto {
  id: string; actionType: string; status: string; description: string; amount: number;
  reason: string; decisionReason: string | null; requestedByUserId: string;
  decidedByUserId: string | null; createdAt: string; decidedAt: string | null;
}
export interface HotelFolioDetailsDto {
  folio: { id: string; reservationId: string; currencyCode: string; balance: number; status: string };
  charges: HotelFolioChargeDto[];
  payments: HotelFolioPaymentDto[];
  adjustments: HotelFolioAdjustmentDto[];
  settlement: {
    id: string; settlementType: string; amount: number;
    arInvoiceId: string | null; settledAt: string;
  } | null;
}
export interface HotelNightAuditDto {
  id: string; venueId: string; businessDate: string; status: string;
  journalEntryId: string | null; reportSnapshotJson: string | null; closedAt: string | null;
}
export interface HotelReportReservationDto {
  id: string; guestId: string; guestFirstName?: string | null; guestLastName?: string | null;
  guestName?: string | null; roomId: string | null; roomNumber: string | null;
  checkIn: string; checkOut: string; status: string;
}
export interface HotelOccupancyReportDto {
  venueId: string; from: string; to: string; auditedBusinessDays: number;
  inventoryRoomNights: number; occupiedRoomNights: number; occupancy: number;
  adr: number; revPar: number; roomRevenue: number;
}
export interface HotelArrivalsDeparturesReportDto {
  venueId: string; businessDate: string;
  arrivals: HotelReportReservationDto[]; departures: HotelReportReservationDto[];
}
export interface HotelInHouseReportDto extends HotelReportReservationDto {
  adults: number; children: number; currencyCode: string; balance: number;
}
export interface HotelRevenueByChargeCodeDto {
  code: string; name: string; category: string; amount: number; chargeCount: number;
}
export interface HotelCancellationReportDto {
  venueId: string; from: string; to: string;
  cancelled: HotelReportReservationDto[]; noShows: HotelReportReservationDto[]; feeTotal: number;
}
export interface HotelHousekeepingProductivityDto {
  staffMemberId: string | null; completedTasks: number; averageMinutes: number;
}
export interface HotelFlashReportDto {
  report: Record<string, unknown>; openInHouseBalance: number; activeHousekeepingTasks: number;
}
export const hotelPmsApi = {
  roomTypes: (venueId: string) =>
    api.get<HotelRoomTypeDto[]>('/hotel/room-types', { venueId }),
  createRoomType: (data: {
    idempotencyKey: string; venueId: string; name: string; baseRate: number; capacity: number; amenities?: string[]; overbookingLimitPercent?: number;
  }) => api.post<{ id: string }>('/hotel/room-types', data),
  updateRoomType: (id: string, data: {
    name: string; baseRate: number; capacity: number; isActive: boolean; amenities?: string[]; overbookingLimitPercent?: number;
  }) => api.put<void>(`/hotel/room-types/${id}`, data),
  ratePlans: (venueId: string) => api.get<HotelRatePlanDto[]>('/hotel/rate-plans', { venueId }),
  createRatePlan: (data: {
    venueId: string; code: string; name: string; effectiveFrom: string;
    effectiveTo: string | null; cancellationPolicyJson: string | null; depositPolicyJson: string | null;
  }) => api.post<{ id: string }>('/hotel/rate-plans', data),
  seasonalRates: (ratePlanId: string) =>
    api.get<HotelSeasonalRateDto[]>(`/hotel/rate-plans/${ratePlanId}/seasonal-rates`),
  createSeasonalRate: (data: {
    ratePlanId: string; roomTypeId: string; effectiveFrom: string; effectiveTo: string;
    nightlyRate: number; minimumNights: number;
  }) => api.post<{ id: string }>('/hotel/seasonal-rates', data),
  updateSeasonalRate: (id: string, data: {
    roomTypeId: string; effectiveFrom: string; effectiveTo: string;
    nightlyRate: number; minimumNights: number;
  }) => api.put<void>(`/hotel/seasonal-rates/${id}`, data),
  deleteSeasonalRate: (id: string) =>
    api.delete<void>(`/hotel/seasonal-rates/${id}`),
  chargeCodes: (venueId: string) => api.get<HotelChargeCodeDto[]>('/hotel/charge-codes', { venueId }),
  depositAccountingMapping: (venueId: string) =>
    api.get<HotelDepositAccountingSetupDto>('/hotel/deposit-accounting', { venueId }),
  saveDepositAccountingMapping: (data: {
    venueId: string; assetAccountId: string; depositLiabilityChargeCodeId: string;
  }) => api.put<HotelDepositAccountingMappingDto>('/hotel/deposit-accounting', data),
  createChargeCode: (data: {
    venueId: string; glAccountId: string; code: string; name: string;
    category: string; isTaxable: boolean; requiresApprovalForAdjustment: boolean;
  }) => api.post<{ id: string }>('/hotel/charge-codes', data),
  chargeRules: (venueId: string) => api.get<HotelChargeRuleDto[]>('/hotel/charge-rules', { venueId }),
  createChargeRule: (data: {
    venueId: string; chargeCodeId: string; ruleType: 'Tax' | 'ServiceCharge';
    calculationType: 'Percentage' | 'FixedPerNight';
    calculationBasis: 'RoomRevenue' | 'PrecedingCharges'; rate: number;
    effectiveFrom: string; effectiveTo: string | null; isInclusive: boolean; sequence: number;
  }) => api.post<{ id: string }>('/hotel/charge-rules', data),
  rooms: (venueId: string) =>
    api.get<HotelRoomDto[]>('/hotel/rooms', { venueId }),
  createRoom: (data: {
    idempotencyKey: string; venueId: string; roomTypeId: string;
    roomNumber: string; floor?: string; initialStatus: string; features?: string[];
  }) => api.post<{ id: string }>('/hotel/rooms', data),
  uploadRoomPhoto: (id: string, file: File) => {
    const form = new FormData();
    form.append('file', file);
    return api.postFormData<{ photoUrl: string }>(`/hotel/rooms/${id}/photos`, form);
  },
  changeRoomStatus: (id: string, status: string) =>
    api.put<void>(`/hotel/rooms/${id}/status`, { status }),
  availability: (params: {
    venueId: string; roomTypeId?: string; checkIn: string; checkOut: string;
    adults: number; children: number; ratePlanId?: string;
  }) => api.get<HotelRoomAvailabilityDto[]>('/hotel/availability', stripUndefined(params)),
  guests: (search?: string) =>
    api.getPaged<PagedResponse<HotelGuestDto>>('/hotel/guests', stripUndefined({ search, page: 1, pageSize: 100 })),
  corporateAccounts: () => api.get<HotelCorporateAccountDto[]>('/hotel/corporate-accounts'),
  createCorporateAccount: (data: { code: string; name: string; billingEmail?: string; customerId?: string }) =>
    api.post<{ id: string }>('/hotel/corporate-accounts', data),
  setCorporateFinanceCustomer: (id: string, customerId?: string) =>
    api.put<void>(`/hotel/corporate-accounts/${id}/finance-customer`, { customerId: customerId || null }),
  updateGuestProfile: (id: string, data: { preferencesJson: string; corporateAccountId?: string }) =>
    api.put<void>(`/hotel/guests/${id}/profile`, data),
  mergeGuests: (sourceGuestId: string, targetGuestId: string) =>
    api.post<{ id: string }>(`/hotel/guests/${sourceGuestId}/merge`, { targetGuestId }),
  reservationGroups: (venueId: string) =>
    api.get<HotelReservationGroupDto[]>('/hotel/reservation-groups', { venueId }),
  createReservationGroup: (data: {
    idempotencyKey: string; venueId: string; organizerGuestId?: string;
    code: string; name: string;
  }) => api.post<{ id: string }>('/hotel/reservation-groups', data),
  createGuest: (data: {
    idempotencyKey: string; firstName: string; lastName: string;
    email?: string; phone?: string; identityDocumentType?: string;
    identityDocumentLast4?: string; nationality?: string;
  }) => api.post<{ id: string }>('/hotel/guests', data),
  reservations: (venueId: string, params?: { from?: string; to?: string; status?: string }) =>
    api.getPaged<PagedResponse<HotelReservationDto>>(
      '/hotel/reservations', stripUndefined({ venueId, page: 1, pageSize: 100, ...params }),
    ),
  folioDetails: (id: string) => api.get<HotelFolioDetailsDto>(`/hotel/folios/${id}`),
  folioWindows: (id: string) =>
    api.get<{ id: string; folioId: string; windowNumber: number; name: string; status: string; balance: number }[]>(
      `/hotel/folios/${id}/windows`,
    ),
  createFolioWindow: (folioId: string, name: string) =>
    api.post<{ id: string }>(`/hotel/folios/${folioId}/windows`, { name }),
  createReservation: (data: {
    idempotencyKey: string; venueId: string; guestId: string; roomId?: string | null;
    checkIn: string; checkOut: string; adults: number; children: number;
    ratePlanId?: string; reservationGroupId?: string; roomTypeId?: string | null;
    collection?: PaymentCollectionRequest;
  }) => api.post<BookingPaymentStartDto & { alreadyApplied: boolean }>('/hotel/reservations', data),
  paymentOptions: () => api.get<PaymentCollectionOptionsDto>('/hotel/payment-options'),
  refreshBookingPayment: (attemptId: string) =>
    api.post<{ status: string; bookingId: string }>(`/hotel/reservations/payment-attempts/${attemptId}/refresh`),
  modifyReservation: (id: string, data: {
    checkIn: string; checkOut: string; adults: number; children: number; ratePlanId?: string;
  }) => api.put<void>(`/hotel/reservations/${id}`, data),
  moveReservationRoom: (id: string, roomId: string) =>
    api.post<void>(`/hotel/reservations/${id}/move`, { roomId }),
  checkIn: (id: string) => api.post<void>(`/hotel/reservations/${id}/check-in`),
  collectDeposit: (id: string, data: {
    idempotencyKey: string; amount: number; assetAccountId: string;
    depositLiabilityChargeCodeId: string; paymentMethod: string;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/reservations/${id}/deposit`, data),
  applyDeposit: (folioId: string, data: { paymentId: string; idempotencyKey: string; amount: number }) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folios/${folioId}/deposit-applications`, data),
  postFolioCharge: (folioId: string, data: {
    folioWindowId?: string; chargeCodeId?: string; idempotencyKey: string;
    description: string; amount: number; businessDate?: string; adjustmentReason?: string;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folios/${folioId}/charges`, data),
  transferFolioCharge: (chargeId: string, data: {
    toWindowId: string; idempotencyKey: string; reason: string;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folio-charges/${chargeId}/transfer`, data),
  collectFolioPayment: (folioId: string, data: {
    folioWindowId: string; idempotencyKey: string; amount: number;
    assetAccountId: string; paymentMethod: string;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folios/${folioId}/payments`, data),
  refundFolioPayment: (paymentId: string, data: {
    idempotencyKey: string; amount: number; assetAccountId: string; reason: string;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folio-payments/${paymentId}/refund`, data),
  requestFolioAdjustment: (folioId: string, data: {
    actionType: 'Adjustment' | 'Void'; folioWindowId?: string; chargeCodeId?: string;
    chargeId?: string; idempotencyKey: string; amount: number; description: string; reason: string;
  }) => api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folios/${folioId}/adjustment-requests`, data),
  decideFolioAdjustment: (id: string, approve: boolean, decisionReason?: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/adjustment-requests/${id}/decision`, { approve, decisionReason }),
  settleFolioToCityLedger: (folioId: string, data: { idempotencyKey: string; dueDate?: string }) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folios/${folioId}/city-ledger-settlement`, data),
  closeFolio: (folioId: string, idempotencyKey: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(`/hotel/folios/${folioId}/close`, { idempotencyKey }),
  checkOut: (id: string) => api.post<void>(`/hotel/reservations/${id}/check-out`),
  cancelReservation: (id: string) => api.post<void>(`/hotel/reservations/${id}/cancel`),
  markNoShow: (id: string) => api.post<void>(`/hotel/reservations/${id}/no-show`),
  housekeeping: (venueId: string) =>
    api.getPaged<PagedResponse<HousekeepingTaskDto>>(
      '/hotel/housekeeping', stripUndefined({ venueId, page: 1, pageSize: 100 }),
    ),
  createHousekeepingTask: (data: {
    idempotencyKey: string; roomId: string; priority: string; dueAt?: string;
  }) => api.post<{ id: string }>('/hotel/housekeeping', data),
  changeHousekeepingStatus: (id: string, status: string) =>
    api.post<void>(`/hotel/housekeeping/${id}/status`, { status }),
  nightAudits: (venueId: string, from?: string, to?: string) =>
    api.get<HotelNightAuditDto[]>('/hotel/night-audits', stripUndefined({ venueId, from, to })),
  closeNightAudit: (venueId: string, businessDate: string, idempotencyKey: string) =>
    api.post<{ id: string; alreadyApplied: boolean }>(
      `/hotel/night-audits/close?venueId=${encodeURIComponent(venueId)}&businessDate=${encodeURIComponent(businessDate)}`,
      { idempotencyKey },
    ),
  occupancyReport: (venueId: string, from: string, to: string) =>
    api.get<HotelOccupancyReportDto>('/hotel/reports/occupancy', { venueId, from, to }),
  arrivalsDeparturesReport: (venueId: string, businessDate: string) =>
    api.get<HotelArrivalsDeparturesReportDto>('/hotel/reports/arrivals-departures', { venueId, businessDate }),
  inHouseReport: (venueId: string, businessDate: string) =>
    api.get<HotelInHouseReportDto[]>('/hotel/reports/in-house', { venueId, businessDate }),
  revenueByChargeCodeReport: (venueId: string, from: string, to: string) =>
    api.get<HotelRevenueByChargeCodeDto[]>('/hotel/reports/revenue-by-charge-code', { venueId, from, to }),
  cancellationReport: (venueId: string, from: string, to: string) =>
    api.get<HotelCancellationReportDto>('/hotel/reports/cancellations-no-shows', { venueId, from, to }),
  housekeepingProductivityReport: (venueId: string, from: string, to: string) =>
    api.get<HotelHousekeepingProductivityDto[]>('/hotel/reports/housekeeping-productivity', { venueId, from, to }),
  flashReport: (venueId: string, businessDate: string) =>
    api.get<HotelFlashReportDto>('/hotel/reports/flash', { venueId, businessDate }),
};

// ─── Storefront administration ─────────────────────────────────────
export interface StorefrontCustomerAccountDto {
  id: string;
  entityType: 'Individual' | 'Team' | string;
  teamKind: string | null;
  email: string;
  phone: string | null;
  firstName: string | null;
  lastName: string | null;
  teamName: string | null;
  adminName: string | null;
  teamRole: string | null;
  contractEntityId: string | null;
  status: 'PendingApproval' | 'Approved' | 'Rejected' | 'Suspended' | string;
  isActive: boolean;
  createdAt: string;
  approvedAt: string | null;
}

export const storefrontAdminApi = {
  accounts: (params?: { entityType?: string; status?: string }) =>
    api.get<StorefrontCustomerAccountDto[]>('/storefront/admin/accounts', stripUndefined(params)),
};
