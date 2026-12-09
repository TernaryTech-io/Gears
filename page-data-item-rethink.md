# Page Data Model

# Page Revisions

Currently pages are a bit of a mess with a lot of options and somehow it’s still incredibly difficult to do some things I would consider basic, like:

- Easily retrieve related items.
- Create related items

These changes will cascade down through components and modules, so we will focus on the page level first to get it right and then move through components and modules. For testing purposes we will likely need to apply the changes to a few components to make sure they are working, I suggest:

- Table - for `Model` and `Query` data items
- Form - for `Record` data items.

## Data Item Types

The data item options being confined to the left panel are a bit restricting and confusing. I’d like to pop a modal when configuring a data source. Each page should have a primary data source, but be configurable to have others.

### `Model` Data Item

Meant to bring back all or subset of the models records. It can be filtered, transformed, and have events tied to them.

#### Placeholder Access

- When using the place holders, a builder should have access to the data like they would if it was a table component: `{{ dataItem.rows }}`
- Has all the existing options, but when the Data Item type is `Model`, except `{{ dataItem.Record }}`, that should be removed.

#### Setup Modal

In the modal, these will each represent a tab

- **Source**
  - Assign a source, Project Database, External Database, eventually API source.
  - Assign a model
    - Include (for related items)
      - If the relationship is one to one, the related record automatically becomes an additional `Record` data item.
      - If the relationship is one to many, or many to many, we automatically create a `Model` data source, confined by the key stored in the related property.
- **Filter & Transform**
  - Additional Filters
    - same as current options
  - Transformers
    - same as the current options
- **Event Handling**
  - Refresh Interval - interval to automatically refresh data
    - default 0, never refreshes
    - A warning about setting the intervals too low being bad for performance
    - Refreshing a data source with included models cascades to it’s related models.
  - Ability to create event handlers for existing events
    - Load
    - Error
    - Not Found

#### Misc

- Filter and transform should be done on the module, component or container level.

### `Record` Data Item

Meant to bring back a single record. If a “Projects” page pulls back a Model data item of projects, a “Project” page would pull back a single Project and have a `Record` data item.

#### Placeholder Access

- When using the place holders, a builder should have access to the properties like a record or form: `{{ dataItem.Id }}` or `{{ dataItem.Name }}`
- Has all the existing options, though total will always be one, maybe it can be removed for this type.

#### Setup Modal

- **Source**
  - Assign a source, Project Database, External Database, eventually API source.
  - Assign a model
    - Include (for related items)
      - If the relationship is one to one, the related record automatically becomes an additional `Record` data item.
      - If the relationship is one to many, or many to many, we automatically create a `Model` data source, confined by the key stored in the related property.
  - Address Value
    - By default we create an address variable, or url parameter for `id` for passing the id, allowing them to change it to another value.
- **Event Handling**
  - Refresh Interval - interval to automatically refresh data
    - default 0, never refreshes
    - A warning about setting the intervals too low being bad for performance
    - Refreshing a data source with included models cascades to it’s related models.
  - Ability to create event handlers for existing events
    - Load
    - Error
    - Not Found

### `Query` Data Item

Similar to the `Model` data item,

#### Placeholder Access

- When using the place holders, a builder should have access to the data like they would if it was a table component: `{{ dataItem.rows }}`
- Has all the existing options, but when the Data Item type is `Model`, except `{{ dataItem.Record }}`, that should be removed.

#### Setup Modal

In the modal, these will each represent a tab

- **Source**
  - Assign a source, Project Database, External Database, eventually API source.
  - Assign a Query
    - Include (for related items)
      - If the relationship is one to one, the related record automatically becomes an additional `Record` data item.
      - If the relationship is one to many, or many to many, we automatically create a `Model` data source, confined by the key stored in the related property.
- **Event Handling**
  - Refresh Interval - interval to automatically refresh data
    - default 0, never refreshes
    - A warning about setting the intervals too low being bad for performance
    - Refreshing a data source with included models cascades to it’s related models.
  - Ability to create event handlers for existing events
    - Load
    - Error
    - Not Found

#### Misc

- Filter and transform should be done on the module, component or container level.

## Containers, Components, Modules

Containers and components should allow the assigning of data items from the page level. They can have the create option, but those data items should live on the page level and no longer be exclusive to that container or component.

- Both should have options for filtering and transforming at their own level as opposed to creating new data sources
- Modules should mirror pages, and when added to a page, give the option to map to a data source of the same model / type, or automatically create it.
- Tables, graphs, charts, and other components that require rows should only allow `Model` and `Query` data items.
- Forms should only allow `Record` data items, but any sub-data items can be `Record` or `Model`
- Forms should support Tables, Advanced tables, and Editable tables that display related items and auto-bind to the foreign key.
  - This should include editable tables that allow you to add a record - the added record should inherit the relationship and be assigned the fk of the parent. This should universal behavior even outside of forms, if a table is displaying related items, adding should automatically add the relationship.