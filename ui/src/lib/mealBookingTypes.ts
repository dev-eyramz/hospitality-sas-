// Meal Booking Types

export type ContractEntityType = 'CORPORATE' | 'FAMILY' | 'OTHER';

export interface ContractEntity {
  id: string;
  tenantId: string;
  contractMealPlanId: string | null;
  contractMealPlanName: string | null;
  name: string;
  entityType: ContractEntityType;
  billingMode: 'PREPAID' | 'POSTPAID' | 'PAY_AS_YOU_EAT';
  creditLimit: number;
  creditBalance: number;
  currency: string;
  allowanceAmount: number;
  allowancePeriod: string | null;
  allowExcessCopay: boolean;
  cutoffHoursBefore: number;
  mealTimesPerWeek: number | null;
  mealTimesPerMonth: number | null;
  activeDays: string;
  adminName: string | null;
  adminEmail: string | null;
  adminPhone: string | null;
  contactAddress: string | null;
  payAsYouEatCollectionDays: number | null;
  status: string;
  createdAt: string;
}

export interface ContractMealPlan {
  id: string;
  tenantId: string;
  name: string;
  description: string | null;
  entityType: ContractEntityType;
  billingMode: 'PREPAID' | 'POSTPAID' | 'PAY_AS_YOU_EAT';
  creditLimit: number;
  currency: string;
  allowanceAmount: number;
  allowancePeriod: string | null;
  allowExcessCopay: boolean;
  cutoffHoursBefore: number;
  mealTimesPerWeek: number | null;
  mealTimesPerMonth: number | null;
  activeDays: string;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface ContractInvoice {
  id: string;
  invoiceNumber: string;
  amount: number;
  currency: string;
  periodFrom: string | null;
  periodTo: string | null;
  status: string;
  dueDate: string | null;
  paidAt: string | null;
  paymentReference: string | null;
  lineItems: { description: string; quantity: number; unitPrice: number; total: number }[];
  createdAt: string;
}

export interface EntityMember {
  id: string;
  contractEntityId: string;
  externalId: string | null;
  firstName: string;
  lastName: string;
  email: string | null;
  phone: string | null;
  department: string | null;
  shiftPattern: string | null;
  relationship: string | null;
  ageCategory: string | null;
  isActive: boolean;
  personalAllowanceAmount: number | null;
  personalAllowancePeriod: string | null;
  orderingToken: string | null;
  tokenExpiresAt: string | null;
  preferences: MemberPreferences | null;
  createdAt: string;
}

export interface MemberPreferences {
  isVegetarian: boolean;
  isVegan: boolean;
  isHalal: boolean;
  saltLevel: string;
  pepperLevel: string;
  noOnions: boolean;
  noGarlic: boolean;
  noDairy: boolean;
  noGluten: boolean;
  noNuts: boolean;
  extraPortion: boolean;
  allergies: string | null;
  notes: string | null;
}

export interface MealPlanSchedule {
  id: string;
  tenantId: string;
  currencyCode: string;
  name: string;
  validFrom: string;
  validTo: string;
  activeDays: string;
  mealType: string;
  shiftPattern: string | null;
  menuItems: ScheduleMenuItem[];
  status: string;
  createdAt: string;
}

export interface MealTypeOption {
  id: string;
  code: string;
  displayName: string;
  sortOrder: number;
  isActive: boolean;
}

export interface ScheduleMenuItem {
  menuItemId: string | null;
  name: string;
  price: number;
  description: string | null;
  imageUrl?: string | null;
}

export interface MealOrder {
  id: string;
  contractEntityId: string;
  memberId: string;
  memberName: string;
  mealDate: string;
  mealType: string;
  menuItemName: string;
  quantity: number;
  unitPrice: number;
  totalPrice: number;
  preferences: Record<string, any> | null;
  status: string;
  cutoffTime: string | null;
  servedAt: string | null;
  entityCoveredAmount: number;
  memberCopayAmount: number;
  createdAt: string;
}

export interface AccessLink {
  id: string;
  contractEntityId: string;
  token: string;
  name: string | null;
  validFrom: string;
  validTo: string;
  maxUses: number | null;
  currentUses: number;
  targetShift: string | null;
  allowedMealTypes: string;
  isActive: boolean;
  fullUrl: string;
  createdAt: string;
}

export interface LedgerEntry {
  id: string;
  contractEntityId: string;
  transactionType: string;
  amount: number;
  currency: string;
  runningBalance: number;
  referenceType: string | null;
  referenceId: string | null;
  journalEntryId: string | null;
  paymentMethod: string | null;
  paymentDueAt: string | null;
  description: string | null;
  initiatedBy: string;
  createdAt: string;
}

export interface EntityDashboard {
  totalCreditBalance: number;
  totalMembers: number;
  activeMembers: number;
  ordersToday: number;
  ordersThisWeek: number;
  spendToday: number;
  spendThisWeek: number;
  recentOrders: RecentOrder[];
}

export interface RecentOrder {
  id: string;
  memberName: string;
  menuItemName: string;
  mealType: string;
  mealDate: string;
  status: string;
  totalPrice: number;
  createdAt: string;
}

export interface KitchenSummary {
  deliveryDate: string;
  totalOrders: number;
  totalValueByCurrency: Record<string, number>;
  mealTypeBreakdown: Record<string, number>;
  dietaryBreakdown: Record<string, number>;
  orderLines: KitchenOrderLine[];
}

export interface KitchenOrderLine {
  menuItemName: string;
  quantity: number;
  preferenceCounts: Record<string, number>;
}
