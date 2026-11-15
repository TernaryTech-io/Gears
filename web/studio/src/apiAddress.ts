// Where an environment's app API serves a model, for people calling it with an Api Key:
// https://{Gears}/{environment}/api/{interface}/{model}. The key belongs to one project (and one
// environment), so the address doesn't name the project; the interface names the data source in
// it: the project's own (IOnlineShop → online-shop), or an External Data Source's (ICrmDatabase →
// crm-database). The server matches both names ignoring case and dashes (HostingEndpoints.cs, and
// Ternary.Data's resolver). The app's own pages call it at /apps/{environment}/{stub}/api/… instead.
import { toKebabCase } from './casing'

/** The API's address in an environment: https://{Gears}/{environment}/api. */
export const apiBase = (environment: string) => `${window.location.origin}/${environment}/api`

/** A record interface's part of the address: IOnlineShop → online-shop. */
export const interfaceSegment = (recordInterface: string) => toKebabCase(recordInterface.replace(/^I(?=[A-Z])/, ''))

/** A model's address: its record interface (IOnlineShop) and its name (OrderLine → order-line). */
export const apiAddress = (environment: string, recordInterface: string, model: string) =>
  `${apiBase(environment)}/${interfaceSegment(recordInterface)}/${toKebabCase(model)}`
