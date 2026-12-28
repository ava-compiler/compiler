1. Compiler responsibilities
These should live inside the compiler, not as ordinary standard-library implementations.
1.1 Frontend
Component	Compiler responsibility
Lexer	Tokenisation
Parser	Syntax parsing
Abstract Syntax Tree	Build and manage AST
Symbol table	Track declarations and identifiers
Name resolution	Resolve variable and function references
Type checker	Validate types
Type inference	Infer types where supported
Generic resolution	Resolve generic types and methods
Overload resolution	Select appropriate methods
Semantic analysis	Validate program meaning
Constant evaluation	Evaluate compile-time expressions
Diagnostic engine	Errors, warnings and suggestions
1.2 Intermediate representation
Your compiler should have an intermediate representation (IR) between the source language and machine code.
Component	Purpose
Intermediate representation	Platform-independent program representation
Control-flow graph	Represent execution paths
Static single assignment	Track variable definitions
Dominator analysis	Analyse control flow
Use-def chains	Track variable dependencies
Def-use chains	Track value usage
Data-flow analysis	Analyse program properties
Call graph	Track function calls
Dependency analysis	Identify dependencies
Liveness analysis	Identify variable lifetimes
Alias analysis	Determine potential memory aliasing
1.3 Compiler optimisation algorithms
These belong in the compiler optimisation pipeline.
Algorithm	Purpose
Constant folding	Evaluate constant expressions
Constant propagation	Propagate known values
Dead code elimination	Remove unnecessary code
Dead store elimination	Remove unnecessary writes
Common subexpression elimination	Reuse equivalent calculations
Copy propagation	Remove redundant copies
Function inlining	Replace function calls with function bodies
Tail-call optimisation	Optimise eligible tail calls
Loop unrolling	Expand loop iterations
Loop invariant code motion	Move invariant calculations
Strength reduction	Replace expensive operations
Induction variable elimination	Simplify loop variables
Escape analysis	Determine object escape behaviour
Bounds-check elimination	Remove provably unnecessary checks
Devirtualisation	Replace indirect calls with direct calls
Instruction scheduling	Optimise instruction ordering
Register allocation	Allocate CPU registers
Instruction selection	Select machine instructions
Peephole optimisation	Optimise small instruction sequences
Vectorisation	Generate SIMD operations
1.4 Backend
Component	Purpose
Target architecture	CPU architecture support
Instruction selection	Generate target instructions
Register allocation	Assign physical registers
Stack frame generation	Manage function stack frames
Calling conventions	Function call interoperability
Object file generation	Generate object files
Linking support	Resolve external symbols
Debug information	Generate debugging metadata
ABI implementation	Binary interoperability
Relocation handling	Resolve address references
1.5 Runtime integration
Some runtime facilities are compiler-assisted rather than exclusively compiler-owned.
Component	Responsibility
Memory model	Define memory semantics
Garbage collection integration	Coordinate allocation and collection
Exception handling	Generate exception-handling support
Stack unwinding	Support exception propagation
Thread-local storage	Manage thread-local variables
Atomic operations	Generate atomic instructions
Coroutine lowering	Transform coroutine constructs
Async/await lowering	Transform asynchronous operations
Closure conversion	Implement closures
Pattern matching lowering	Transform pattern matching
Reflection metadata	Generate required metadata
2. Core standard library
These should be available to every installation of the language. They form the foundation that developers expect from a general-purpose language.
2.1 Fundamental types and collections
Component	Include	Reason
Boolean	Core	Fundamental type
Integer types	Core	Fundamental types
Floating-point types	Core	Fundamental types
Character	Core	Text processing
String	Core	Essential text representation
Byte	Core	Binary operations
Fixed arrays	Core	Fundamental collection
Dynamic arrays	Core	General-purpose collection
Slices	Core	Collection views
Tuples	Core	Grouped values
Enumerations	Core	Named constants
Option / Maybe	Core	Represent optional values
Result / Either	Core	Represent success and failure
Stack	Core	Common collection
Queue	Core	Common collection
Deque	Core	Double-ended collection
Hash map	Core	Key-value storage
Hash set	Core	Unique-value storage
Linked list	Core	General-purpose collection
I would also include iterators, ranges, collection interfaces and generic collection support.
2.2 Essential algorithms
These should be immediately available without installing additional packages.
Algorithm	Include
Linear search	Core
Binary search	Core
Quick sort	Core
Merge sort	Core
Heap sort	Core
Insertion sort	Core
Min/max	Core
Reverse	Core
Shuffle	Core
Binary search helpers	Core
Min/max element	Core
Sum	Core
Average	Core
Map	Core
Filter	Core
Reduce / Fold	Core
Zip	Core
Flatten	Core
Distinct	Core
Partition	Core
These are frequently used operations, and having consistent implementations avoids developers reinventing them.
2.3 Essential mathematical functionality
Component	Include
Absolute value	Core
Minimum / Maximum	Core
Square root	Core
Power	Core
Exponential	Core
Logarithms	Core
Trigonometric functions	Core
Rounding	Core
Floor / Ceiling	Core
GCD / LCM	Core
Random number generation	Core
Constants (π, e)	Core
Complex numbers	Optional
Matrices	Optional
Linear algebra	Optional
Statistics	Optional
Numerical integration	Optional
2.4 Essential text and binary functionality
Component	Include
String concatenation	Core
String comparison	Core
String searching	Core
String splitting	Core
String replacement	Core
String formatting	Core
UTF-8 encoding	Core
UTF-8 decoding	Core
Unicode normalisation	Core
Byte buffers	Core
Hexadecimal encoding	Core
Base64 encoding	Core
URL encoding	Core
Regular expressions	Optional
Advanced Unicode processing	Optional
3. Optional standard library modules
These should be distributed with the language ecosystem but imported explicitly.

For example:
import System.Collections.Advanced;
import System.Algorithms.Graph;
import System.Numerics.LinearAlgebra;


The exact syntax can differ depending on your language design.
3.1 Advanced collections
Data structure	Module
AVL tree	Collections.Advanced
Red-black tree	Collections.Advanced
B-tree	Collections.Advanced
B+ tree	Collections.Advanced
Splay tree	Collections.Advanced
Treap	Collections.Advanced
Trie	Collections.Advanced
Radix tree	Collections.Advanced
Suffix tree	Collections.Advanced
Segment tree	Collections.Advanced
Fenwick tree	Collections.Advanced
Interval tree	Collections.Advanced
Skip list	Collections.Advanced
Rope	Collections.Advanced
Bloom filter	Collections.Probabilistic
Cuckoo hash table	Collections.Advanced
Fibonacci heap	Collections.Advanced
Persistent collections	Collections.Persistent
Lock-free collections	Collections.Concurrent
R-tree	Collections.Spatial
Quad tree	Collections.Spatial
Octree	Collections.Spatial
Wavelet tree	Collections.Advanced
Merkle tree	Collections.Cryptography
3.2 Advanced algorithms
Algorithm	Module
Breadth-first search	Algorithms.Graph
Depth-first search	Algorithms.Graph
Dijkstra	Algorithms.Graph
Bellman-Ford	Algorithms.Graph
Floyd-Warshall	Algorithms.Graph
A*	Algorithms.Graph
Prim	Algorithms.Graph
Kruskal	Algorithms.Graph
Tarjan	Algorithms.Graph
Kosaraju	Algorithms.Graph
Topological sorting	Algorithms.Graph
Maximum flow	Algorithms.Graph
Minimum cut	Algorithms.Graph
Knuth-Morris-Pratt	Algorithms.String
Boyer-Moore	Algorithms.String
Rabin-Karp	Algorithms.String
Aho-Corasick	Algorithms.String
Manacher	Algorithms.String
Levenshtein distance	Algorithms.String
Longest common subsequence	Algorithms.DynamicProgramming
Knapsack	Algorithms.DynamicProgramming
Matrix chain multiplication	Algorithms.DynamicProgramming
Convex hull	Algorithms.Geometry
Graham scan	Algorithms.Geometry
Delaunay triangulation	Algorithms.Geometry
Voronoi diagrams	Algorithms.Geometry
FFT	Algorithms.Numerical
Newton-Raphson	Algorithms.Numerical
3.3 Cryptography
I would make cryptography a separate optional module, with a security-focused API.
Component	Module
SHA-256	Cryptography.Hashing
SHA-384	Cryptography.Hashing
SHA-512	Cryptography.Hashing
SHA-3	Cryptography.Hashing
BLAKE2	Cryptography.Hashing
BLAKE3	Cryptography.Hashing
HMAC	Cryptography.Authentication
HKDF	Cryptography.KeyDerivation
PBKDF2	Cryptography.KeyDerivation
Argon2id	Cryptography.KeyDerivation
AES	Cryptography.Symmetric
ChaCha20-Poly1305	Cryptography.Symmetric
RSA	Cryptography.Asymmetric
Ed25519	Cryptography.Signatures
X25519	Cryptography.KeyExchange
Certificate validation	Cryptography.X509
These should use vetted implementations, secure defaults and constant-time operations where required.
3.4 Concurrency and parallel computing
Some basic concurrency primitives should be core runtime facilities, but more specialised functionality can be optional.
Component	Module
Threads	Threading
Tasks	Threading
Mutexes	Threading
Semaphores	Threading
Read-write locks	Threading
Condition variables	Threading
Atomic operations	Threading
Channels	Threading
Thread pools	Threading
Work stealing	Parallel
Parallel sorting	Parallel
Parallel map/reduce	Parallel
Parallel prefix sum	Parallel
SIMD abstractions	Numerics.SIMD
GPU computing	Compute.GPU
3.5 Numerical computing
Component	Module
Complex numbers	Numerics
Vectors	Numerics.LinearAlgebra
Matrices	Numerics.LinearAlgebra
Matrix decomposition	Numerics.LinearAlgebra
Eigenvalues	Numerics.LinearAlgebra
Eigenvectors	Numerics.LinearAlgebra
Fourier transforms	Numerics.Transforms
Statistical distributions	Numerics.Statistics
Probability	Numerics.Statistics
Regression	Numerics.Statistics
Numerical integration	Numerics.Integration
Numerical differentiation	Numerics.Differentiation
Arbitrary precision	Numerics.BigNumbers
Decimal arithmetic	Numerics.Decimal
3.6 Compression and serialisation
Component	Module
Huffman coding	Compression
LZ77	Compression
LZ78	Compression
LZW	Compression
DEFLATE	Compression
Brotli	Compression
Zstandard	Compression
Gzip	Compression
JSON	Serialization
XML	Serialization
TOML	Serialization
YAML	Serialization
Protocol Buffers	Serialization
MessagePack	Serialization
CBOR	Serialization
4. External packages rather than standard library
Some functionality is better kept outside the standard library altogether.

This prevents the language installation from becoming unnecessarily large and allows independent development.
Area	Examples
Database drivers	PostgreSQL, MySQL, SQLite
Web frameworks	HTTP servers, routing, middleware
Machine learning	Neural networks, tensor libraries
Computer vision	Image recognition, image processing
Game development	Physics engines, rendering engines
GUI frameworks	Desktop application development
Cloud SDKs	Azure, AWS, GCP
Distributed computing	Cluster management
Blockchain	Blockchain clients and frameworks
Robotics	Robotics frameworks
Scientific computing	Domain-specific numerical packages
Audio processing	Audio codecs, DSP frameworks
Video processing	Video codecs, media pipelines
5. Final proposed architecture
I would organise the entire language ecosystem into five layers: