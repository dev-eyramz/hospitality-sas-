export interface TenantSummary {
  id: string;
  name: string;
  subdomain: string;
  status: string;
  planTier: string;
  venueTypeDefault: string | null;
  venueCount: number;
  staffCount: number;
  createdAt: string;
}

export interface TenantDetail {
  id: string;
  name: string;
  subdomain: string;
  status: string;
  planTier: string;
  billingEmail: string | null;
  maxVenues: number | null;
  maxStaff: number | null;
  venueTypeDefault: string | null;
  createdAt: string;
}

export interface TenantUsage {
  tenantId: string;
  venueCount: number;
  maxVenues: number | null;
  staffCount: number;
  maxStaff: number | null;
  ordersLast30Days: number;
  asOf: string;
}

export interface FeatureFlag {
  featureKey: string;
  enabled: boolean;
  updatedAt: string;
}

export type PlatformAdminRole = 'SuperAdmin' | 'Admin' | 'SupportViewer';

export interface PlatformAdminSummary {
  id: string;
  email: string;
  role: PlatformAdminRole;
  isActive: boolean;
  createdAt: string;
}

export interface AuditEntry {
  id: number;
  tenantId: string | null;
  tableName: string;
  rowId: string | null;
  operation: string;
  actorAdminId: string | null;
  newData: string | null;
  occurredAt: string;
}

export interface PaymentGatewayConfig {
  id: string;
  purpose: 'collection' | 'third_party';
  provider: string;
  serviceLabel: string | null;
  apiBaseUrl: string | null;
  apiUsername: string | null;
  hasApiPassword: boolean;
  hasXAuth: boolean;
  hasPayoutApiPassword: boolean;
  hasPayoutXAuth: boolean;
  webhookUrl: string | null;
  isActive: boolean;
  isThirdPartyPaymentActive: boolean;
  createdAt: string;
}

export interface PlatformAdminUser {
  email: string;
  tokenType: string;
  role?: PlatformAdminRole;
}

export interface IntegrationConfig {
  id: string;
  tenantId: string;
  integrationType: string;
  provider: string;
  configJson: Record<string, any>;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

// Platform subscription types
export interface SubscriptionPlan {
  id: string;
  planKey: string;
  displayName: string;
  description: string | null;
  monthlyPrice: number | null;
  annualPrice: number | null;
  discountType: 'none' | 'percentage' | 'fixed';
  discountValue: number | null;
  payoutPartnerCode: string | null;
  payoutPartnerName: string | null;
  payoutAccountType: 'bank' | 'momo' | null;
  payoutAccountName: string | null;
  hasPayoutAccountNumber: boolean;
  currency: string;
  maxVenues: number | null;
  maxStaff: number | null;
  sortOrder: number;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
  activeSubscribers: number;
  totalSubscribers: number;
  manualModuleKeys?: string[];
  moduleKeys?: string[];
  bundleKeys?: string[];
}

export interface PlatformModuleCatalogItem {
  id: string; moduleKey: string; displayName: string; description: string | null;
  category: string; isAddon: boolean; defaultMonthlyPrice: number | null; defaultAnnualPrice: number | null;
  currency: string; usageUnit: string | null; isActive: boolean; sortOrder: number;
}
export interface PlatformBundleCatalogItem {
  id: string; bundleKey: string; displayName: string; description: string | null;
  moduleKeys: string[]; commonAddonKeys: string[];
  modules: { moduleKey: string; displayName: string; description: string | null; includedByDefault: boolean;
    defaultMonthlyPrice: number | null; defaultAnnualPrice: number | null; currency: string; category: string }[];
}
export interface TenantAddonRequestItem {
  id: string; tenantId: string; tenantName: string; moduleKey: string; moduleName: string;
  reason: string | null; status: string; reviewedBy: string | null; reviewedAt: string | null; createdAt: string;
}
export interface TenantModuleSubscriptionItem {
  id: string; tenantId: string; moduleKey: string; moduleName: string;
  status: string; source: string; billingCycle: string | null; amount: number; currency: string;
  startsAt: string; endsAt: string | null;
}
export interface TenantEntitlementsResult {
  tenantId: string; planKey: string | null; subscriptionStatus: string | null; legacyAllowAll: boolean;
  entitlements: { moduleKey: string; displayName: string; category: string; isAddon: boolean; source: string; status: string }[];
}
export interface TenantUsageSummaryItem { meterKey: string; displayName: string; unit: string; aggregation: string; moduleKey: string | null; quantity: number; periodStart: string; periodEnd: string; }

export interface TenantSubscription {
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
  createdAt: string;
}

export interface SubscriptionInvoice {
  id: string;
  subscriptionId: string;
  tenantId: string;
  amount: number;
  currency: string;
  status: string;
  purpose: string;
  planKey: string;
  paymentReference: string | null;
  paymentMethod: string | null;
  failureReason: string | null;
  dueDate: string;
  paidAt: string | null;
  createdAt: string;
  provider: string;
  providerReference: string | null;
  paymentPhone: string | null;
  paymentNetwork: string | null;
  gatewayConfigId: string | null;
  manualReconciledAt: string | null;
  manualReconciledBy: string | null;
  manualReconciliationReference: string | null;
}

export interface PlatformBillingConfig {
  id: string;
  provider: string;
  apiBaseUrl: string | null;
  apiUsername: string;
  hasApiPassword: boolean;
  merchantCode: string;
  webhookUrl: string | null;
  isActive: boolean;
  strictModuleEntitlementEnforcement: boolean;
  entitlementUiMode: 'hide' | 'lock';
  usageBillingMode: 'tracked_only' | 'bill_overage';
  publicStorefrontBypass: boolean;
  updatedAt: string;
  hasPayoutApiPassword: boolean;
  hasPayoutXAuth: boolean;
  payoutPartnerCode: string | null;
  payoutAccountType: 'bank' | 'momo' | null;
  payoutAccountName: string | null;
  payoutAccountNumberMasked: string | null;
  settlementMode: 'immediate' | 'accumulate';
}

export interface PlatformSettlementConfig {
  payoutPartnerCode: string | null;
  payoutPartnerName: string | null;
  payoutAccountType: 'bank' | 'momo' | null;
  payoutAccountName: string | null;
  payoutAccountNumberMasked: string | null;
  settlementMode: 'immediate' | 'accumulate';
  updatedAt: string | null;
}
